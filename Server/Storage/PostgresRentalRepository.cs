using Npgsql;

namespace CarRentalSystem.Server.Storage;

public sealed class PostgresRentalRepository : IDisposable
{
    public const string DefaultConnectionString =
        "Host=127.0.0.1;Port=5432;Database=car_rental;Username=rental;Password=rental_local_password";

    private readonly NpgsqlDataSource _dataSource;

    public PostgresRentalRepository(string connectionString)
    {
        _dataSource = NpgsqlDataSource.Create(connectionString);
    }

    public void CheckConnection()
    {
        using var connection = _dataSource.OpenConnection();
        using var command = new NpgsqlCommand("SELECT * FROM search_cars(NULL) LIMIT 0", connection);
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
        try
        {
            var result = operation(new RentalDataSession(connection, transaction));
            transaction.Commit();
            return result;
        }
        catch
        {
            transaction.Rollback();
            throw;
        }
    }

	public T WriteWithoutTransaction<T>(Func<RentalDataSession, T> operation)
	{
		using var connection = _dataSource.OpenConnection();
		return operation(new RentalDataSession(connection));
	}

	public void Dispose() => _dataSource.Dispose();
}
