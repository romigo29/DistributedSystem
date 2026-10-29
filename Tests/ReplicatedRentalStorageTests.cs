using System.Text.Json;
using CarRentalSystem.Server;
using CarRentalSystem.Server.Storage;
using CarRentalSystem.Shared.Models;
using CarRentalSystem.Shared.Protocol;
using Xunit;

namespace CarRentalSystem.Tests;

public sealed class ReplicatedRentalStorageTests : IDisposable
{
	private readonly PostgresTestDatabase _primaryDatabase = new();
	private readonly PostgresTestDatabase _replicaDatabase = new();
	private readonly SwitchableRentalRepository _primary;
	private readonly SwitchableRentalRepository _replica;

	public ReplicatedRentalStorageTests()
	{
		_primary = new SwitchableRentalRepository(_primaryDatabase.Repository);
		_replica = new SwitchableRentalRepository(_replicaDatabase.Repository);
	}

	[Fact]
	public void Initialize_CreatesMatchingAvailablePrimaryAndReplica()
	{
		var storage = CreateStorage();

		Assert.True(storage.Initialize());
		Assert.Equal(StorageState.Available, _primary.GetState());
		Assert.Equal(StorageState.Available, _replica.GetState());
		Assert.Equal(3, _primaryDatabase.Repository.Read(db => db.SearchCars(null)).Count);
		Assert.Equal(3, _replicaDatabase.Repository.Read(db => db.SearchCars(null)).Count);
		AssertCopiesAreEqual();
	}

	[Fact]
	public void Write_WhenBothCopiesAreAvailable_ReplicatesData()
	{
		var storage = CreateInitializedStorage();
		var handler = CreateHandler(storage);

		var response = SendCreateRental(handler);

		Assert.True(response.Success);
		Assert.True(_primary.WriteCount > 0);
		Assert.True(_replica.WriteCount > 0);
		AssertCopiesAreEqual();
	}

	[Fact]
	public void Update_ChangesRentalInPrimaryAndReplica()
	{
		var storage = CreateInitializedStorage();
		var handler = CreateHandler(storage);
		var createResponse = SendCreateRental(handler);

		Assert.True(createResponse.Success);

		var cancelResponse = SendCancelRental(handler, rentalId: 1);

		Assert.True(cancelResponse.Success);
		Assert.Equal(
			RentalStatus.Cancelled,
			_primaryDatabase.Repository.Read(db => db.GetRental(1))!.Status);
		Assert.Equal(
			RentalStatus.Cancelled,
			_replicaDatabase.Repository.Read(db => db.GetRental(1))!.Status);
	}

	[Fact]
	public void Read_WhenPrimaryIsUnavailable_DetectsPrimaryFailure()
	{
		_primary.IsAvailable = false;
		var storage = CreateInitializedStorage();

		storage.Read(
			new StorageOperationContext("Client 1", "SearchCar"),
			db => db.SearchCars(null));

		Assert.True(_primary.StateCheckCount >= 2);
		Assert.Equal(0, _primary.ReadCount);
	}

	[Fact]
	public void Read_WhenPrimaryIsUnavailable_SelectsAvailableReplica()
	{
		_primary.IsAvailable = false;
		var storage = CreateInitializedStorage();

		var cars = storage.Read(
			new StorageOperationContext("Client 1", "SearchCar"),
			db => db.SearchCars(null));

		Assert.Equal(3, cars.Count);
		Assert.Equal(0, _primary.ReadCount);
		Assert.Equal(1, _replica.ReadCount);
	}

	[Fact]
	public void CreateRental_WhenPrimaryIsUnavailable_SucceedsThroughReplica()
	{
		_primary.IsAvailable = false;
		var storage = CreateInitializedStorage();
		var handler = CreateHandler(storage);

		var response = SendCreateRental(handler);

		Assert.True(response.Success);
		Assert.Empty(_primaryDatabase.Repository.Read(db => db.GetRentals()));
		Assert.Single(_replicaDatabase.Repository.Read(db => db.GetRentals()));
		Assert.True(_replica.WriteCount > 0);
	}

	[Fact]
	public void Read_WhenPrimaryBecomesAvailable_RestoresPrimary()
	{
		var storage = CreateStorageAfterFailoverWrite();

		_primary.IsAvailable = true;
		var cars = storage.Read(
			new StorageOperationContext("Client 1", "SearchCar"),
			db => db.SearchCars(null));

		Assert.Equal(StorageState.Available, _primary.GetState());
		Assert.Equal(3, cars.Count);
		Assert.Single(_primaryDatabase.Repository.Read(db => db.GetRentals()));
		Assert.True(_primary.WriteCount > 0);
	}

	[Fact]
	public void Recovery_SynchronizesReplicaDataToPrimary()
	{
		var storage = CreateStorageAfterFailoverWrite();
		_primary.IsAvailable = true;

		storage.Read(
			new StorageOperationContext("Client 1", "SearchCar"),
			db => db.SearchCars(null));

		var primaryRental = _primaryDatabase.Repository.Read(db => db.GetRental(1));
		var replicaRental = _replicaDatabase.Repository.Read(db => db.GetRental(1));
		Assert.NotNull(primaryRental);
		Assert.NotNull(replicaRental);
		Assert.Equal(replicaRental.Status, primaryRental.Status);
		Assert.Single(_primaryDatabase.Repository.Read(db => db.GetPayments()));
	}

	[Fact]
	public void Recovery_AfterSynchronization_PrimaryAndReplicaMatch()
	{
		var storage = CreateStorageAfterFailoverWrite();
		_primary.IsAvailable = true;

		storage.Read(
			new StorageOperationContext("Client 1", "SearchCar"),
			db => db.SearchCars(null));

		AssertCopiesAreEqual();
	}

	public void Dispose()
	{
		_replicaDatabase.Dispose();
		_primaryDatabase.Dispose();
	}

	private ReplicatedRentalStorage CreateStorage()
	{
		return new ReplicatedRentalStorage(_primary, _replica);
	}

	private ReplicatedRentalStorage CreateInitializedStorage()
	{
		var storage = CreateStorage();
		Assert.True(storage.Initialize());
		return storage;
	}

	private ReplicatedRentalStorage CreateStorageAfterFailoverWrite()
	{
		_primary.IsAvailable = false;
		var storage = CreateInitializedStorage();
		var response = SendCreateRental(CreateHandler(storage));

		Assert.True(response.Success);
		Assert.Empty(_primaryDatabase.Repository.Read(db => db.GetRentals()));
		Assert.Single(_replicaDatabase.Repository.Read(db => db.GetRentals()));

		return storage;
	}

	private static RequestHandler CreateHandler(ReplicatedRentalStorage storage)
	{
		return new RequestHandler(
			new RentalBusinessLogic(
				storage,
				raceConditionDelay: TimeSpan.Zero));
	}

	private static Response SendCreateRental(RequestHandler handler)
	{
		var request = new Request
		{
			ClientId = "Client 2",
			Operation = OperationType.CreateRental,
			Payload = JsonSerializer.SerializeToElement(
				new CreateRentalPayload(
					"1",
					"1",
					"01.05.2027",
					"02.05.2027"))
		};

		return handler.Handle(JsonSerializer.Serialize(request));
	}

	private static Response SendCancelRental(
		RequestHandler handler,
		int rentalId)
	{
		var request = new Request
		{
			ClientId = "Client 1",
			Operation = OperationType.CancelRental,
			Payload = JsonSerializer.SerializeToElement(
				new CancelRentalPayload(rentalId.ToString()))
		};

		return handler.Handle(JsonSerializer.Serialize(request));
	}

	private void AssertCopiesAreEqual()
	{
		var primarySnapshot = _primaryDatabase.Repository.Read(
			db => db.ExportReplicationSnapshot());
		var replicaSnapshot = _replicaDatabase.Repository.Read(
			db => db.ExportReplicationSnapshot());

		Assert.Equal(
			JsonSerializer.Serialize(primarySnapshot),
			JsonSerializer.Serialize(replicaSnapshot));
	}

	private sealed class SwitchableRentalRepository : IRentalRepository
	{
		private readonly PostgresRentalRepository _repository;

		public SwitchableRentalRepository(PostgresRentalRepository repository)
		{
			_repository = repository;
		}

		public bool IsAvailable { get; set; } = true;
		public int StateCheckCount { get; private set; }
		public int ReadCount { get; private set; }
		public int WriteCount { get; private set; }

		public StorageState GetState()
		{
			StateCheckCount++;
			return IsAvailable
				? _repository.GetState()
				: StorageState.Unavailable;
		}

		public T Read<T>(Func<RentalDataSession, T> operation)
		{
			EnsureAvailable();
			ReadCount++;
			return _repository.Read(operation);
		}

		public T Write<T>(Func<RentalDataSession, T> operation)
		{
			EnsureAvailable();
			WriteCount++;
			return _repository.Write(operation);
		}

		private void EnsureAvailable()
		{
			if (!IsAvailable)
				throw new InvalidOperationException("Экземпляр хранилища недоступен.");
		}
	}
}
