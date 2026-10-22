using CarRentalSystem.Server.Infrastructure;
using CarRentalSystem.Shared.Models;
using CarRentalSystem.Shared.Protocol;
using System.Text.Json;

namespace CarRentalSystem.Server.Storage;

public sealed record StorageOperationContext(string ClientId, string Operation);


public sealed class ReplicatedRentalStorage
{
	private readonly PostgresRentalRepository _primary;
	private readonly PostgresRentalRepository? _replica;
	private readonly object _replicationLock = new();
	private readonly List<string> _failoverOperations = [];

	private bool _replicaContainsLatestData;

	public ReplicatedRentalStorage(
		PostgresRentalRepository primary,
		PostgresRentalRepository? replica = null)
	{
		_primary = primary;
		_replica = replica;
	}

	public bool Initialize()
	{
		var primaryState = _primary.GetState();
		var replicaState = _replica?.GetState() ?? StorageState.Unavailable;

		LogState("Primary", primaryState);
		LogState("Replica", replicaState);

		if (primaryState == StorageState.Unavailable &&
			replicaState == StorageState.Unavailable)
		{
			ServerLog.Write(
				"Запуск невозможен: Primary и Replica недоступны.");
			return false;
		}

		if (primaryState == StorageState.Unavailable)
		{
			_replicaContainsLatestData = true;
			ServerLog.Write("Сервер запущен в режиме Failover.");
			return true;
		}

		if (replicaState == StorageState.Unavailable)
		{
			ServerLog.Write(
				"Сервер запущен без репликации: Replica недоступна.");
			return true;
		}

		var primarySnapshot = CreateSnapshot(_primary);
		var replicaSnapshot = CreateSnapshot(_replica!);
		var copiesAreEqual = primarySnapshot.Data == replicaSnapshot.Data;

		ServerLog.Write(
			copiesAreEqual
				? "Начальное состояние: Primary = Replica"
				: "Начальное состояние: Primary != Replica. Требуется синхронизация.");

		return copiesAreEqual;
	}

	public T Read<T>(
		StorageOperationContext context,
		Func<RentalDataSession, T> operation)
	{
		var repository = GetAvailableRepository(context);
		var result = repository.Read(operation);

		ServerLog.Write("Request", "SUCCESS");
		return result;
	}

	public T Write<T>(
		StorageOperationContext context,
		Func<RentalDataSession, T> operation)
	{
		lock (_replicationLock)
		{
			if (_replica is null)
				return _primary.Write(operation);

			var repository = GetAvailableRepository(context);

			if (ReferenceEquals(repository, _replica))
				return WriteToReplica(context, operation);

			if (_replica.GetState() == StorageState.Unavailable)
			{
				ServerLog.Write("Replica", "UNAVAILABLE");
				ServerLog.Write("Replication", "FAIL");

				throw new DomainException(
					ErrorCode.StorageUnavailable,
					"Изменение отклонено: Replica недоступна, " +
					"репликация невозможна.");
			}

			return WriteToPrimaryAndReplica(context, operation);
		}
	}

	public void SynchronizePrimaryFromReplica()
	{
		lock (_replicationLock)
		{
			if (!_replicaContainsLatestData)
				return;

			ServerLog.Write("Recovery", "START");
			ServerLog.Write("Primary", "CHECK");

			var primaryState = _primary.GetState();
			LogState("Primary", primaryState);

			if (primaryState == StorageState.Unavailable)
			{
				ServerLog.Write("Recovery", "WAITING");
				return;
			}

			if (_replica is null)
			{
				ServerLog.Write("Recovery", "FAIL");
				throw new DomainException(
					ErrorCode.SynchronizationFailed,
					"Replica не настроена.");
			}

			ServerLog.Write("Replica", "CHECK");
			var replicaState = _replica.GetState();
			LogState("Replica", replicaState);

			if (replicaState == StorageState.Unavailable)
			{
				ServerLog.Write("Recovery", "FAIL");
				throw new DomainException(
					ErrorCode.StorageUnavailable,
					"Primary восстановлен, но актуальная Replica недоступна.");
			}

			var primaryBefore = CreateSnapshot(_primary);
			var replicaBefore = CreateSnapshot(_replica);

			ServerLog.Write("Primary", "DATA", primaryBefore.Summary);
			ServerLog.Write("Replica", "DATA", replicaBefore.Summary);

			if (primaryBefore.Data == replicaBefore.Data)
			{
				_replicaContainsLatestData = false;
				_failoverOperations.Clear();
				ServerLog.Write("Consistency", "PRIMARY = REPLICA");
				ServerLog.Write("Recovery", "NOT REQUIRED");
				return;
			}

			ServerLog.Write("Consistency", "PRIMARY != REPLICA");
			ServerLog.Write(
				_failoverOperations.Count == 0
					? "Failover operations -> NONE"
					: $"Failover operations -> {string.Join(", ", _failoverOperations)}");
			ServerLog.Write("Synchronization", "START");
			ServerLog.Write("Synchronization source", "Replica");
			ServerLog.Write("Synchronization target", "Primary");

			try
			{
				var snapshot = _replica.Read(
					db => db.ExportReplicationSnapshot());

				_primary.Write(db =>
				{
					db.ReplaceReplicationSnapshot(snapshot);
					return true;
				});
			}
			catch (Exception exception)
			{
				ServerLog.Write("Synchronization", "FAIL");
				throw new DomainException(
					ErrorCode.SynchronizationFailed,
					$"Не удалось восстановить Primary: {exception.Message}");
			}

			var primaryAfter = CreateSnapshot(_primary);
			var replicaAfter = CreateSnapshot(_replica);

			if (primaryAfter.Data != replicaAfter.Data)
			{
				ServerLog.Write("Consistency", "PRIMARY != REPLICA");
				ServerLog.Write("Synchronization", "FAIL");
				throw new DomainException(
					ErrorCode.InconsistentData,
					"Данные после синхронизации не совпадают.");
			}

			_replicaContainsLatestData = false;
			_failoverOperations.Clear();
			ServerLog.Write("Synchronization", "SUCCESS");
			ServerLog.Write("Consistency", "PRIMARY = REPLICA");
			ServerLog.Write("Recovery", "SUCCESS");
		}
	}

	private T WriteToPrimaryAndReplica<T>(
		StorageOperationContext context,
		Func<RentalDataSession, T> operation)
	{
		var primaryBefore = CreateSnapshot(_primary);
		var replicaBefore = CreateSnapshot(_replica!);

		ServerLog.Write($"Client {context.ClientId} -> {context.Operation}");

		T result;
		try
		{
			ServerLog.Write("Primary", "UPDATE", "State=AVAILABLE");
			result = _primary.Write(operation);
			ServerLog.Write("Primary", "SUCCESS", "State=AVAILABLE");
		}
		catch
		{
			ServerLog.Write("Primary", "FAIL", $"State={GetState(_primary)}");
			throw;
		}

		ServerLog.Write("Replication", "START");

		try
		{
			ServerLog.Write("Replica", "UPDATE", "State=AVAILABLE");
			_replica!.Write(operation);
			ServerLog.Write("Replica", "SUCCESS", "State=AVAILABLE");
			ServerLog.Write("Replication", "SUCCESS");
		}
		catch
		{
			ServerLog.Write("Replica", "FAIL", $"State={GetState(_replica!)}");
			ServerLog.Write("Replication", "FAIL");
			throw;
		}

		var primaryAfter = CreateSnapshot(_primary);
		var replicaAfter = CreateSnapshot(_replica!);

		ServerLog.Write(
			"Primary",
			"DATA",
			$"\nBEFORE REPLICA {primaryBefore.Summary} -> " +
			$"\nAFTER REPLICA {primaryAfter.Summary}");
		ServerLog.Write(
			"Replica",
			"DATA",
			$"\nBEFORE REPLICA {replicaBefore.Summary} -> " +
			$"\nAFTER REPLICA {replicaAfter.Summary}");

		var copiesAreEqual = primaryAfter.Data == replicaAfter.Data;
		ServerLog.Write(
			"Consistency",
			copiesAreEqual ? "PRIMARY = REPLICA" : "PRIMARY != REPLICA");

		if (!copiesAreEqual)
		{
			throw new DomainException(
				ErrorCode.InconsistentData,
				"После репликации данные Primary и Replica различаются.");
		}

		return result;
	}

	private T WriteToReplica<T>(
		StorageOperationContext context,
		Func<RentalDataSession, T> operation)
	{
		if (_replica is null)
		{
			throw new DomainException(
				ErrorCode.StorageUnavailable,
				"Failover невозможен: Replica не настроена.");
		}

		var replicaBefore = CreateSnapshot(_replica);

		try
		{
			ServerLog.Write("Replica", "UPDATE", "State=AVAILABLE");
			var result = _replica.Write(operation);

			_replicaContainsLatestData = true;
			_failoverOperations.Add(
				$"Client {context.ClientId}: {context.Operation}");

			ServerLog.Write("Replica", "SUCCESS", "State=AVAILABLE");

			var replicaAfter = CreateSnapshot(_replica);
			ServerLog.Write(
				"Replica",
				"DATA",
				$"{replicaBefore.Summary} -> {replicaAfter.Summary}");
			ServerLog.Write(
				"Consistency",
				"CHECK DEFERRED",
				"Primary=UNAVAILABLE");
			ServerLog.Write("Request", "SUCCESS");

			return result;
		}
		catch
		{
			ServerLog.Write("Replica", "FAIL", $"State={GetState(_replica)}");
			ServerLog.Write("Request", "FAIL");
			throw;
		}
	}

	private PostgresRentalRepository GetAvailableRepository(
		StorageOperationContext context)
	{
		ServerLog.Write(
			$"Request received: Client {context.ClientId} -> {context.Operation}");
		ServerLog.Write("Primary", "CHECK");

		var primaryState = _primary.GetState();
		LogState("Primary", primaryState);

		if (primaryState == StorageState.Available)
		{
			if (_replicaContainsLatestData)
			{
				ServerLog.Write("Primary", "RECOVERED");
				ServerLog.Write("Synchronization", "REQUIRED");
				SynchronizePrimaryFromReplica();
			}

			return _primary;
		}

		ServerLog.Write("Failover", "START");
		ServerLog.Write("Replica", "CHECK");

		if (_replica is null)
		{
			ServerLog.Write("Replica", "UNAVAILABLE");
			ServerLog.Write("Failover", "FAIL");
			throw new DomainException(
				ErrorCode.StorageUnavailable,
				"Failover невозможен: Replica не настроена.");
		}

		var replicaState = _replica.GetState();
		LogState("Replica", replicaState);

		if (replicaState == StorageState.Unavailable)
		{
			ServerLog.Write("Failover", "FAIL");
			throw new DomainException(
				ErrorCode.StorageUnavailable,
				"Primary и Replica недоступны.");
		}

		ServerLog.Write("Request redirected to Replica");
		return _replica;
	}

	private static (string Data, string Summary) CreateSnapshot(
		PostgresRentalRepository repository)
	{
		return repository.Read(db =>
		{
			var snapshot = db.ExportReplicationSnapshot();
			var rentalStates = string.Join(
				", ",
				snapshot.Rentals.Select(rental => $"{rental.Id}:{rental.Status}"));
			var paymentStates = string.Join(
				", ",
				snapshot.Payments.Select(payment => $"{payment.Id}:{payment.Status}"));

			return (
				JsonSerializer.Serialize(snapshot),
				$"Cars={snapshot.Cars.Count}; " +
				$"Rentals=[{rentalStates}]; " +
				$"Payments=[{paymentStates}]");
		});
	}

	private static string GetState(PostgresRentalRepository repository)
	{
		return repository.GetState() == StorageState.Available
			? "AVAILABLE"
			: "UNAVAILABLE";
	}

	private static void LogState(string instance, StorageState state)
	{
		ServerLog.Write(
			instance,
			state == StorageState.Available ? "AVAILABLE" : "UNAVAILABLE");
	}
}
