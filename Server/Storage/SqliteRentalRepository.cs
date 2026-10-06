using Microsoft.Data.Sqlite;

namespace CarRentalSystem.Server.Storage;

public sealed class SqliteRentalRepository
{
    public string DatabasePath { get; }
    private readonly string _connectionString;

    public SqliteRentalRepository(string databasePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);
        DatabasePath = Path.GetFullPath(databasePath);
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = DatabasePath,
            ForeignKeys = true,
            DefaultTimeout = 30,
            Pooling = false
        }.ToString();
    }

    public void Initialize()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(DatabasePath)!);
        using var connection = OpenConnection();
        using (var command = connection.CreateCommand())
        {
            command.CommandText = "PRAGMA journal_mode=WAL;";
            command.ExecuteScalar();
        }

        using var transaction = connection.BeginTransaction(deferred: false);
        using var version = connection.CreateCommand();
        version.Transaction = transaction;
        version.CommandText = "PRAGMA user_version;";
        var currentVersion = Convert.ToInt32(version.ExecuteScalar());
        if (currentVersion == 0)
        {
            ExecuteResource(connection, transaction, "schema.sql");
            ExecuteResource(connection, transaction, "seed.sql");
            version.CommandText = "PRAGMA user_version=1;";
            version.ExecuteNonQuery();
        }
        else if (currentVersion != 1)
        {
            throw new InvalidOperationException($"Неподдерживаемая версия БД: {currentVersion}");
        }
        transaction.Commit();
    }

    public T Read<T>(Func<RentalDataSession, T> operation)
    {
        using var connection = OpenConnection();
        using var transaction = connection.BeginTransaction(deferred: true);
        var result = operation(new RentalDataSession(connection, transaction));
        transaction.Commit();
        return result;
    }

    public T Write<T>(Func<RentalDataSession, T> operation)
    {
        using var connection = OpenConnection();
        // BEGIN IMMEDIATE: проверка доступности и запись защищены между соединениями/процессами.
        // Dispose без Commit откатывает все изменения при исключении.
        using var transaction = connection.BeginTransaction(deferred: false);
        var result = operation(new RentalDataSession(connection, transaction));
        transaction.Commit();
        return result;
    }

    private SqliteConnection OpenConnection()
    {
        var connection = new SqliteConnection(_connectionString);
        try
        {
            connection.Open();
            return connection;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    private static void ExecuteResource(SqliteConnection connection, SqliteTransaction transaction, string name)
    {
        using var stream = typeof(SqliteRentalRepository).Assembly.GetManifestResourceStream(
            $"CarRentalSystem.Server.Storage.{name}")
            ?? throw new InvalidOperationException($"Не найден ресурс БД: {name}");
        using var reader = new StreamReader(stream);
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = reader.ReadToEnd();
        command.ExecuteNonQuery();
    }
}
