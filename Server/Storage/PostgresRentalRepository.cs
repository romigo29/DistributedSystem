using Npgsql;
using CarRentalSystem.Server.Infrastructure;

namespace CarRentalSystem.Server.Storage;

public sealed class PostgresRentalRepository : IRentalRepository, IDisposable
{
	private readonly NpgsqlDataSource _dataSource;

	public PostgresRentalRepository(string connectionString)
	{
		_dataSource = NpgsqlDataSource.Create(connectionString);
	}

	public void CheckConnection()
	{
		using var connection = _dataSource.OpenConnection();
		using var command = new NpgsqlCommand("SELECT 1", connection);
		using var reader = command.ExecuteReader();
	}

	public T Read<T>(Func<RentalDataSession, T> operation)
	{
		using var connection = _dataSource.OpenConnection();
		return operation(new RentalDataSession(connection));
	}

	public T Write<T>(Func<RentalDataSession, T> operation)
	{
		using var connection = _dataSource.OpenConnection();
		using var transaction = connection.BeginTransaction();
		ServerLog.Write("БД", "BEGIN");
		try
		{
			var result = operation(new RentalDataSession(connection, transaction));
			transaction.Commit();
			ServerLog.Write("БД", "COMMIT", "изменения сохранены");
			return result;
		}
		catch
		{
			transaction.Rollback();
			ServerLog.Write("БД", "ROLLBACK", "откат изменений");
			throw;
		}
	}

	public StorageState GetState()
	{
		try
		{
			CheckConnection();
			return StorageState.Available;
		}
		catch
		{
			return StorageState.Unavailable;
		}
	}

	public void Dispose() => _dataSource.Dispose();
}
