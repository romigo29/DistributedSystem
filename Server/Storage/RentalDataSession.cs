using System.Globalization;
using CarRentalSystem.Shared.Models;
using Microsoft.Data.Sqlite;

namespace CarRentalSystem.Server.Storage;

// Живёт только внутри Read/Write: соединение и транзакция не разделяются между запросами.
public sealed class RentalDataSession
{
    private readonly SqliteConnection _connection;
    private readonly SqliteTransaction _transaction;

    internal RentalDataSession(SqliteConnection connection, SqliteTransaction transaction)
    {
        _connection = connection;
        _transaction = transaction;
    }

    public List<Car> SearchCars(string? city) => Query(
        """
        SELECT c.* FROM Cars c JOIN Locations l ON l.Id = c.LocationId
        WHERE $city IS NULL OR l.City = $city COLLATE NOCASE ORDER BY c.Id;
        """, ReadCar, ("$city", string.IsNullOrWhiteSpace(city) ? null : city.Trim()));

    public Car? GetCar(int id) => Query("SELECT * FROM Cars WHERE Id=$id;", ReadCar, ("$id", id)).SingleOrDefault();

    public bool CustomerExists(int id)
    {
        using var command = Command("SELECT EXISTS(SELECT 1 FROM Customers WHERE Id=$id);", ("$id", id));
        return Convert.ToInt32(command.ExecuteScalar()) == 1;
    }

    public bool HasConflictingRental(int carId, DateTime startDate, DateTime endDate)
    {
        using var command = Command("""
            SELECT EXISTS(SELECT 1 FROM Rentals WHERE CarId=$car AND Status IN (0,1)
                AND StartDate <= $end AND EndDate >= $start);
            """, ("$car", carId), ("$start", Date(startDate)), ("$end", Date(endDate)));
        return Convert.ToInt32(command.ExecuteScalar()) == 1;
    }

    public Rental? GetRental(int id) => Query("""
        SELECT r.*, p.Id AS PaymentId FROM Rentals r LEFT JOIN Payments p ON p.RentalId=r.Id
        WHERE r.Id=$id;
        """, ReadRental, ("$id", id)).SingleOrDefault();

    public List<Rental> GetRentals() => Query("""
        SELECT r.*, p.Id AS PaymentId FROM Rentals r LEFT JOIN Payments p ON p.RentalId=r.Id ORDER BY r.Id;
        """, ReadRental);

    public List<Payment> GetPayments() => Query("SELECT * FROM Payments ORDER BY Id;", ReadPayment);

    public void AddRental(Rental rental)
    {
        using var command = Command("""
            INSERT INTO Rentals (CarId, CustomerId, PickupLocationId, StartDate, EndDate, Status)
            VALUES ($car, $customer, $pickup, $start, $end, $status) RETURNING Id;
            """, ("$car", rental.CarId), ("$customer", rental.CustomerId),
            ("$pickup", rental.PickupLocationId), ("$start", Date(rental.StartDate)),
            ("$end", Date(rental.EndDate)), ("$status", (int)rental.Status));
        rental.Id = Convert.ToInt32(command.ExecuteScalar());
    }

    public void AddPayment(Payment payment)
    {
        using var command = Command("""
            INSERT INTO Payments (RentalId, AmountCents, Status) VALUES ($rental, $amount, $status) RETURNING Id;
            """, ("$rental", payment.RentalId), ("$amount", Cents(payment.Amount)),
            ("$status", (int)payment.Status));
        payment.Id = Convert.ToInt32(command.ExecuteScalar());
    }

    public void SaveRental(Rental rental)
    {
        using var command = Command("""
            UPDATE Rentals SET Status=$status, ActualReturnDate=$returned, ReturnLocationId=$location WHERE Id=$id;
            """, ("$status", (int)rental.Status), ("$returned", Timestamp(rental.ActualReturnDate)),
            ("$location", rental.ReturnLocationId), ("$id", rental.Id));
        if (command.ExecuteNonQuery() != 1)
            throw new InvalidOperationException("Аренда исчезла во время изменения.");
    }

    public void CompletePayment(int rentalId, DateTime paidAt)
    {
        using var command = Command("""
            UPDATE Payments SET Status=1, PaidAt=$paid WHERE RentalId=$rental AND Status=0;
            """, ("$paid", Timestamp(paidAt)), ("$rental", rentalId));
        if (command.ExecuteNonQuery() != 1)
            throw new InvalidOperationException("Не найден ожидающий оплаты платёж аренды.");
    }

    private SqliteCommand Command(string sql, params (string Name, object? Value)[] parameters)
    {
        var command = _connection.CreateCommand();
        command.Transaction = _transaction;
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        return command;
    }

    private List<T> Query<T>(string sql, Func<SqliteDataReader, T> map,
        params (string Name, object? Value)[] parameters)
    {
        using var command = Command(sql, parameters);
        using var reader = command.ExecuteReader();
        var items = new List<T>();
        while (reader.Read()) items.Add(map(reader));
        return items;
    }

    private static Car ReadCar(SqliteDataReader reader) => new()
    {
        Id = Convert.ToInt32(reader["Id"]),
        Make = (string)reader["Make"], Model = (string)reader["Model"],
        Year = Convert.ToInt32(reader["Year"]), LicensePlate = (string)reader["LicensePlate"],
        PricePerDay = Convert.ToInt64(reader["PricePerDayCents"]) / 100m,
        LocationId = Convert.ToInt32(reader["LocationId"]), IsAvailable = Convert.ToInt32(reader["IsAvailable"]) == 1
    };

    private static Rental ReadRental(SqliteDataReader reader) => new()
    {
        Id = Convert.ToInt32(reader["Id"]), CarId = Convert.ToInt32(reader["CarId"]),
        CustomerId = Convert.ToInt32(reader["CustomerId"]),
        PickupLocationId = Convert.ToInt32(reader["PickupLocationId"]),
        ReturnLocationId = NullableInt(reader["ReturnLocationId"]),
        StartDate = DateTime.ParseExact((string)reader["StartDate"], "yyyy-MM-dd", CultureInfo.InvariantCulture),
        EndDate = DateTime.ParseExact((string)reader["EndDate"], "yyyy-MM-dd", CultureInfo.InvariantCulture),
        ActualReturnDate = ReadTimestamp(reader["ActualReturnDate"]),
        Status = (RentalStatus)Convert.ToInt32(reader["Status"]), PaymentId = NullableInt(reader["PaymentId"])
    };

    private static Payment ReadPayment(SqliteDataReader reader) => new()
    {
        Id = Convert.ToInt32(reader["Id"]), RentalId = Convert.ToInt32(reader["RentalId"]),
        Amount = Convert.ToInt64(reader["AmountCents"]) / 100m,
        Status = (PaymentStatus)Convert.ToInt32(reader["Status"]), PaidAt = ReadTimestamp(reader["PaidAt"])
    };

    private static int? NullableInt(object value) => value is DBNull ? null : Convert.ToInt32(value);
    private static DateTime? ReadTimestamp(object value) => value is DBNull ? null :
        DateTime.Parse((string)value, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);
    private static string Date(DateTime value) => value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    private static string? Timestamp(DateTime? value) => value?.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);
    private static long Cents(decimal value)
    {
        var cents = value * 100m;
        if (cents != decimal.Truncate(cents))
            throw new ArgumentException("Денежная сумма должна содержать не более двух знаков после запятой.");
        return checked((long)cents);
    }
}
