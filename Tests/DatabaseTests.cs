using System.Text.Json;
using CarRentalSystem.Server;
using CarRentalSystem.Server.Storage;
using CarRentalSystem.Shared.Models;
using CarRentalSystem.Shared.Protocol;
using Microsoft.Data.Sqlite;
using Xunit;

namespace CarRentalSystem.Tests;

public sealed class DatabaseTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "CarRentalTests", Guid.NewGuid().ToString("N"));
    private readonly SqliteRentalRepository _repository;
    private readonly RequestHandler _handler;

    public DatabaseTests()
    {
        _repository = new SqliteRentalRepository(Path.Combine(_directory, "rental.db"));
        _repository.Initialize();
        _handler = Handler(_repository);
    }

    [Fact]
    public void InitializeAgain_PreservesBookingsAndDoesNotDuplicateSeed()
    {
        var created = CreateRental(_handler);
        Assert.True(created.Success);
        var reopened = new SqliteRentalRepository(_repository.DatabasePath);
        reopened.Initialize();
        Assert.Equal(3, reopened.Read(db => db.SearchCars(null)).Count);
        Assert.True(reopened.Read(db => db.CustomerExists(2)));
        var rental = Assert.Single(reopened.Read(db => db.GetRentals()));
        var payment = Assert.Single(reopened.Read(db => db.GetPayments()));
        Assert.Equal(rental.Id, payment.RentalId);
        Assert.Equal(payment.Id, rental.PaymentId);
        Assert.Equal(105m, payment.Amount);
        Assert.False(CreateRental(Handler(reopened)).Success);
    }

    [Fact]
    public void Search_UsesDatabaseJoinAndParameterizedFilter()
    {
        Execute("UPDATE Locations SET City='Minsk' WHERE Id=1;");
        var result = Send(_handler, OperationType.SearchCar, new SearchCarPayload("minsk"));
        Assert.True(result.Success);
        Assert.Equal(2, result.Data!.Value.Deserialize<List<Car>>()!.Count);
        Assert.Empty(_repository.Read(db => db.SearchCars("' OR 1=1 --")));
    }

    [Fact]
    public void Cancel_PersistsAndReleasesPeriod()
    {
        var created = CreateRental(_handler).Data!.Value.Deserialize<Rental>()!;
        var response = Send(_handler, OperationType.CancelRental, new CancelRentalPayload(created.Id.ToString()));
        Assert.True(response.Success);
        Assert.Equal(RentalStatus.Cancelled, _repository.Read(db => db.GetRental(created.Id))!.Status);
        Assert.True(CreateRental(_handler).Success);
        Assert.False(Send(_handler, OperationType.ReturnCar, new ReturnCarPayload(created.Id.ToString())).Success);
    }

    [Fact]
    public void Return_PersistsRentalAndPaymentTogether()
    {
        var created = CreateRental(_handler).Data!.Value.Deserialize<Rental>()!;
        Assert.True(Send(_handler, OperationType.ReturnCar, new ReturnCarPayload(created.Id.ToString())).Success);
        var reopened = new SqliteRentalRepository(_repository.DatabasePath);
        var rental = reopened.Read(db => db.GetRental(created.Id))!;
        var payment = Assert.Single(reopened.Read(db => db.GetPayments()));
        Assert.Equal(RentalStatus.Completed, rental.Status);
        Assert.Equal(PaymentStatus.Completed, payment.Status);
        Assert.NotNull(rental.ActualReturnDate);
        Assert.Equal(rental.ActualReturnDate, payment.PaidAt);
        Assert.Equal(DateTimeKind.Utc, payment.PaidAt!.Value.Kind);
        Assert.Equal(rental.PickupLocationId, rental.ReturnLocationId);
        Assert.False(Send(_handler, OperationType.ReturnCar, new ReturnCarPayload(created.Id.ToString())).Success);
        Assert.False(Send(_handler, OperationType.CancelRental, new CancelRentalPayload(created.Id.ToString())).Success);
        Assert.True(CreateRental(_handler).Success);
    }

    [Fact]
    public void PaymentInsertFailure_RollsBackRentalAndDoesNotRaiseCreatedEvent()
    {
        Execute("CREATE TRIGGER FailPayment BEFORE INSERT ON Payments BEGIN SELECT RAISE(ABORT, 'test failure'); END;");
        var logic = new RentalBusinessLogic(_repository, TimeSpan.Zero);
        var eventRaised = false;
        logic.RentalCreated += _ => eventRaised = true;
        var response = CreateRental(new RequestHandler(logic));
        Assert.False(response.Success);
        Assert.Equal(ErrorCode.InternalError, response.Error);
        Assert.False(eventRaised);
        Assert.Empty(_repository.Read(db => db.GetRentals()));
        Assert.Empty(_repository.Read(db => db.GetPayments()));
    }

    [Fact]
    public void PaymentUpdateFailure_RollsBackReturn()
    {
        var rental = CreateRental(_handler).Data!.Value.Deserialize<Rental>()!;
        Execute("CREATE TRIGGER FailPayment BEFORE UPDATE ON Payments BEGIN SELECT RAISE(ABORT, 'test failure'); END;");
        Assert.False(Send(_handler, OperationType.ReturnCar, new ReturnCarPayload(rental.Id.ToString())).Success);
        var stored = _repository.Read(db => db.GetRental(rental.Id))!;
        Assert.Equal(RentalStatus.Reserved, stored.Status);
        Assert.Null(stored.ActualReturnDate);
        Assert.Equal(PaymentStatus.Pending, Assert.Single(_repository.Read(db => db.GetPayments())).Status);
    }

    [Fact]
    public async Task IndependentHandlers_ConcurrentBooking_HasExactlyOneWinner()
    {
        var secondHandler = Handler(new SqliteRentalRepository(_repository.DatabasePath));
        using var ready = new Barrier(2);
        Task<Response> Start(RequestHandler handler) => Task.Run(() =>
        {
            Assert.True(ready.SignalAndWait(TimeSpan.FromSeconds(10)));
            return CreateRental(handler);
        });
        var responses = await Task.WhenAll(Start(_handler), Start(secondHandler));
        Assert.Single(responses, response => response.Success);
        Assert.Single(responses, response => !response.Success && response.Error == ErrorCode.InvalidInput);
        Assert.Single(_repository.Read(db => db.GetRentals()));
        Assert.Single(_repository.Read(db => db.GetPayments()));
    }

    [Theory]
    [InlineData("UPDATE Cars SET LocationId=999 WHERE Id=1;")]
    [InlineData("UPDATE Cars SET PricePerDayCents=-1 WHERE Id=1;")]
    [InlineData("UPDATE Cars SET LicensePlate='1AA 1111' WHERE Id=2;")]
    [InlineData("UPDATE Customers SET Email='jan.novak@example.com' WHERE Id=2;")]
    [InlineData("UPDATE Customers SET DriverLicenseNumber='DL123456' WHERE Id=2;")]
    [InlineData("INSERT INTO Payments(RentalId,AmountCents) VALUES(999,100);")]
    [InlineData("INSERT INTO Rentals(CarId,CustomerId,PickupLocationId,StartDate,EndDate) VALUES(1,1,1,'2027-02-30','2027-03-05');")]
    [InlineData("INSERT INTO Rentals(CarId,CustomerId,PickupLocationId,StartDate,EndDate) VALUES(1,1,1,'2027-05-10','2027-05-01');")]
    public void Database_RejectsIntegrityViolations(string sql)
    {
        var exception = Assert.Throws<SqliteException>(() => Execute(sql));
        Assert.Equal(19, exception.SqliteErrorCode);
    }

    [Fact]
    public void Database_RejectsDirectOverlappingInsertAndUpdate()
    {
        Assert.True(CreateRental(_handler).Success);
        var insert = Assert.Throws<SqliteException>(() => Execute("""
            INSERT INTO Rentals(CarId,CustomerId,PickupLocationId,StartDate,EndDate)
            VALUES(1,2,1,'2027-05-03','2027-05-06');
            """));
        Assert.Contains("rental_period_conflict", insert.Message);
        Execute("""
            INSERT INTO Rentals(CarId,CustomerId,PickupLocationId,StartDate,EndDate)
            VALUES(1,2,1,'2027-05-04','2027-05-06');
            """);
        var update = Assert.Throws<SqliteException>(() => Execute("UPDATE Rentals SET StartDate='2027-05-03' WHERE Id=2;"));
        Assert.Contains("rental_period_conflict", update.Message);
    }

    [Theory]
    [InlineData("999", "1", ErrorCode.ObjectNotFound)]
    [InlineData("1", "999", ErrorCode.ObjectNotFound)]
    [InlineData("1", "1", ErrorCode.InvalidInput)]
    public void InvalidOrUnavailableResource_DoesNotWrite(string carId, string customerId, ErrorCode error)
    {
        Execute("UPDATE Cars SET IsAvailable=0 WHERE Id=1;");
        var response = Send(_handler, OperationType.CreateRental,
            new CreateRentalPayload(carId, customerId, "01.05.2027", "03.05.2027"));
        Assert.False(response.Success);
        Assert.Equal(error, response.Error);
        Assert.Empty(_repository.Read(db => db.GetRentals()));
    }

    private static RequestHandler Handler(SqliteRentalRepository repository) =>
        new(new RentalBusinessLogic(repository, TimeSpan.Zero));

    private static Response CreateRental(RequestHandler handler) => Send(handler, OperationType.CreateRental,
        new CreateRentalPayload("1", "1", "01.05.2027", "03.05.2027"));

    private static Response Send<T>(RequestHandler handler, OperationType operation, T payload) =>
        handler.Handle(JsonSerializer.Serialize(new Request
        {
            Operation = operation, Payload = JsonSerializer.SerializeToElement(payload)
        }));

    private void Execute(string sql)
    {
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = _repository.DatabasePath, ForeignKeys = true, Pooling = false
        }.ToString());
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    public void Dispose()
    {
        if (Directory.Exists(_directory)) Directory.Delete(_directory, recursive: true);
    }
}
