using System.Data;
using CarRentalSystem.Shared.Models;
using Npgsql;
using NpgsqlTypes;

namespace CarRentalSystem.Server.Storage;

public sealed partial class RentalDataSession
{
    private readonly NpgsqlConnection _connection;
    private readonly NpgsqlTransaction? _transaction;

	internal RentalDataSession(NpgsqlConnection connection, NpgsqlTransaction? transaction = null)
    {
        _connection = connection;
        _transaction = transaction;
    }

    public List<Car> SearchCars(string? city)
    {
        using var command = CreateCommand("SELECT * FROM search_cars(@city)");
        command.Parameters.AddWithValue("city", NpgsqlDbType.Text,
            string.IsNullOrWhiteSpace(city) ? DBNull.Value : city.Trim());

        using var reader = command.ExecuteReader();
        var cars = new List<Car>();
        while (reader.Read())
            cars.Add(ReadCar(reader));
        return cars;
    }

    public Car? GetCar(int id)
    {
        using var command = CreateCommand("SELECT * FROM get_car(@id)");
        command.Parameters.AddWithValue("id", id);
        using var reader = command.ExecuteReader();
        return reader.Read() ? ReadCar(reader) : null;
    }

    public bool CustomerExists(int id)
    {
        using var command = CreateCommand("SELECT EXISTS(SELECT 1 FROM customers WHERE id=@id)");
        command.Parameters.AddWithValue("id", id);
        return (bool)command.ExecuteScalar()!;
    }

    public bool HasConflictingRental(int carId, DateTime startDate, DateTime endDate)
    {
        using var command = CreateCommand("SELECT has_conflicting_rental(@car, @start, @end)");
        command.Parameters.AddWithValue("car", carId);
        command.Parameters.AddWithValue("start", NpgsqlDbType.Date, startDate);
        command.Parameters.AddWithValue("end", NpgsqlDbType.Date, endDate);
        return (bool)command.ExecuteScalar()!;
    }

    public Rental? GetRental(int id)
    {
        using var command = CreateCommand("SELECT * FROM get_rental(@id)");
        command.Parameters.AddWithValue("id", id);
        using var reader = command.ExecuteReader();
        return reader.Read() ? ReadRental(reader) : null;
    }

    public List<Rental> GetRentals()
    {
        using var command = CreateCommand("SELECT * FROM rental_details ORDER BY id");
        using var reader = command.ExecuteReader();
        var rentals = new List<Rental>();
        while (reader.Read())
            rentals.Add(ReadRental(reader));
        return rentals;
    }

    public List<Payment> GetPayments()
    {
        using var command = CreateCommand("SELECT * FROM payments ORDER BY id");
        using var reader = command.ExecuteReader();
        var payments = new List<Payment>();
        while (reader.Read())
            payments.Add(ReadPayment(reader));
        return payments;
    }

    public void AddRental(Rental rental)
    {
        using var command = CreateProcedure("add_rental");
        command.Parameters.AddWithValue("p_car", rental.CarId);
        command.Parameters.AddWithValue("p_customer", rental.CustomerId);
        command.Parameters.AddWithValue("p_pickup", rental.PickupLocationId);
        command.Parameters.AddWithValue("p_start", NpgsqlDbType.Date, rental.StartDate);
        command.Parameters.AddWithValue("p_end", NpgsqlDbType.Date, rental.EndDate);
        command.Parameters.AddWithValue("p_status", (int)rental.Status);
        command.Parameters.AddWithValue("p_id", NpgsqlDbType.Integer, DBNull.Value);
        rental.Id = Convert.ToInt32(command.ExecuteScalar());
    }

    public void AddPayment(Payment payment)
    {
        using var command = CreateProcedure("add_payment");
        command.Parameters.AddWithValue("p_rental", payment.RentalId);
        command.Parameters.AddWithValue("p_amount", ToCents(payment.Amount));
        command.Parameters.AddWithValue("p_status", (int)payment.Status);
        command.Parameters.AddWithValue("p_id", NpgsqlDbType.Integer, DBNull.Value);
        payment.Id = Convert.ToInt32(command.ExecuteScalar());
    }

    public void SaveRental(Rental rental)
    {
        using var command = CreateProcedure("save_rental");
        command.Parameters.AddWithValue("p_id", rental.Id);
        command.Parameters.AddWithValue("p_status", (int)rental.Status);
        command.Parameters.AddWithValue("p_returned", NpgsqlDbType.TimestampTz,
            (object?)rental.ActualReturnDate ?? DBNull.Value);
        command.Parameters.AddWithValue("p_location", NpgsqlDbType.Integer,
            (object?)rental.ReturnLocationId ?? DBNull.Value);
        command.ExecuteNonQuery();
    }

    public void CompletePayment(int rentalId, DateTime paidAt)
    {
        using var command = CreateProcedure("complete_payment");
        command.Parameters.AddWithValue("p_rental", rentalId);
        command.Parameters.AddWithValue("p_paid", NpgsqlDbType.TimestampTz, paidAt);
        command.ExecuteNonQuery();
    }

    private NpgsqlCommand CreateProcedure(string name)
    {
        var command = CreateCommand(name);
        command.CommandType = CommandType.StoredProcedure;
        return command;
    }

    private NpgsqlCommand CreateCommand(string sql)
    {
        var command = _connection.CreateCommand();
        command.Transaction = _transaction;
        command.CommandText = sql;
        return command;
    }

    private static Car ReadCar(NpgsqlDataReader reader) => new()
    {
        Id = Convert.ToInt32(reader["Id"]),
        Make = (string)reader["Make"],
        Model = (string)reader["Model"],
        Year = Convert.ToInt32(reader["Year"]),
        LicensePlate = (string)reader["LicensePlate"],
        PricePerDay = Convert.ToInt64(reader["PricePerDayCents"]) / 100m,
        LocationId = Convert.ToInt32(reader["LocationId"]),
        IsAvailable = (bool)reader["IsAvailable"]
    };

    private static Rental ReadRental(NpgsqlDataReader reader) => new()
    {
        Id = Convert.ToInt32(reader["Id"]),
        CarId = Convert.ToInt32(reader["CarId"]),
        CustomerId = Convert.ToInt32(reader["CustomerId"]),
        PickupLocationId = Convert.ToInt32(reader["PickupLocationId"]),
        ReturnLocationId = ReadNullableInt(reader["ReturnLocationId"]),
        StartDate = (DateTime)reader["StartDate"],
        EndDate = (DateTime)reader["EndDate"],
        ActualReturnDate = ReadTimestamp(reader["ActualReturnDate"]),
        Status = (RentalStatus)Convert.ToInt32(reader["Status"]),
        PaymentId = ReadNullableInt(reader["PaymentId"])
    };

    private static Payment ReadPayment(NpgsqlDataReader reader) => new()
    {
        Id = Convert.ToInt32(reader["Id"]),
        RentalId = Convert.ToInt32(reader["RentalId"]),
        Amount = Convert.ToInt64(reader["AmountCents"]) / 100m,
        Status = (PaymentStatus)Convert.ToInt32(reader["Status"]),
        PaidAt = ReadTimestamp(reader["PaidAt"])
    };

    private static int? ReadNullableInt(object value) => value is DBNull ? null : Convert.ToInt32(value);

    private static DateTime? ReadTimestamp(object value) => value is DBNull ? null : (DateTime)value;

    private static long ToCents(decimal value)
    {
        var cents = value * 100m;
        if (cents != decimal.Truncate(cents))
            throw new ArgumentException("Денежная сумма должна содержать не более двух знаков после запятой.");
        return checked((long)cents);
    }

}
