using CarRentalSystem.Server.Storage;
using Npgsql;

namespace CarRentalSystem.Tests;

// Каждый тест получает собственную схему в отдельной тестовой БД.
public sealed class PostgresTestDatabase : IDisposable
{
    private readonly string _schema = "test_" + Guid.NewGuid().ToString("N");
    public string ConnectionString { get; }
    public PostgresRentalRepository Repository { get; }

    public PostgresTestDatabase()
    {
        var settings = new NpgsqlConnectionStringBuilder(
            Environment.GetEnvironmentVariable("CAR_RENTAL_TEST_CONNECTION_STRING")
                ?? PostgresRentalRepository.DefaultConnectionString);
        settings.Database = "car_rental_tests";
        settings.SearchPath = _schema;
        settings.Pooling = false;
        ConnectionString = settings.ToString();
        Repository = new PostgresRentalRepository(ConnectionString);

        Execute($"CREATE SCHEMA {_schema}");
        try
        {
            using var connection = new NpgsqlConnection(ConnectionString);
            connection.Open();
            using var transaction = connection.BeginTransaction();
            foreach (var file in new[] { "01_schema.sql", "02_procedures.sql", "03_seed.sql" })
            {
                var sql = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Database", file));
                using var command = new NpgsqlCommand(sql, connection, transaction);
                command.ExecuteNonQuery();
            }
            transaction.Commit();
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    public void Execute(string sql)
    {
        using var connection = new NpgsqlConnection(ConnectionString);
        connection.Open();
        using var command = new NpgsqlCommand(sql, connection);
        command.ExecuteNonQuery();
    }

    public void Dispose()
    {
        Repository.Dispose();

        Execute($"DROP SCHEMA IF EXISTS {_schema} CASCADE");
    }
}
