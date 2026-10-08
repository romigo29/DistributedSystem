using System.Text.Json;
using CarRentalSystem.Server;
using CarRentalSystem.Server.Storage;
using CarRentalSystem.Shared.Models;
using CarRentalSystem.Shared.Protocol;
using Npgsql;
using Xunit;

namespace CarRentalSystem.Tests;

public sealed class DatabaseTests : IDisposable
{
    private readonly PostgresTestDatabase _database = new();
    private readonly PostgresRentalRepository _repository;
    private readonly RequestHandler _handler;

    public DatabaseTests()
    {
        _repository = _database.Repository;
        _handler = Handler(_repository);
    }

    [Fact]
    public void Reconnect_PreservesBookingsAndSeed()
    {
        var created = CreateRental(_handler);
        Assert.True(created.Success);
        using var reopened = new PostgresRentalRepository(_database.ConnectionString);
        reopened.CheckConnection();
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
        using var reopened = new PostgresRentalRepository(_database.ConnectionString);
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
        FailPayment("INSERT");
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
        FailPayment("UPDATE");
        Assert.False(Send(_handler, OperationType.ReturnCar, new ReturnCarPayload(rental.Id.ToString())).Success);
        var stored = _repository.Read(db => db.GetRental(rental.Id))!;
        Assert.Equal(RentalStatus.Reserved, stored.Status);
        Assert.Null(stored.ActualReturnDate);
        Assert.Equal(PaymentStatus.Pending, Assert.Single(_repository.Read(db => db.GetPayments())).Status);
    }

    [Fact]
    public async Task IndependentHandlers_ConcurrentBooking_HasExactlyOneWinner()
    {
        using var secondRepository = new PostgresRentalRepository(_database.ConnectionString);
        var secondHandler = Handler(secondRepository);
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
        var exception = Assert.Throws<PostgresException>(() => Execute(sql));
        Assert.True(exception.SqlState.StartsWith("23") || exception.SqlState == "22008",
            $"Unexpected PostgreSQL error: {exception.SqlState}");
    }


    [Theory]
    [InlineData("999", "1", ErrorCode.ObjectNotFound)]
    [InlineData("1", "999", ErrorCode.ObjectNotFound)]
    [InlineData("1", "1", ErrorCode.InvalidInput)]
    public void InvalidOrUnavailableResource_DoesNotWrite(string carId, string customerId, ErrorCode error)
    {
        Execute("UPDATE Cars SET IsAvailable=FALSE WHERE Id=1;");
        var response = Send(_handler, OperationType.CreateRental,
            new CreateRentalPayload(carId, customerId, "01.05.2027", "03.05.2027"));
        Assert.False(response.Success);
        Assert.Equal(error, response.Error);
        Assert.Empty(_repository.Read(db => db.GetRentals()));
    }

    private static RequestHandler Handler(PostgresRentalRepository repository) =>
        new(new RentalBusinessLogic(repository, TimeSpan.Zero));

    private static Response CreateRental(RequestHandler handler) => Send(handler, OperationType.CreateRental,
        new CreateRentalPayload("1", "1", "01.05.2027", "03.05.2027"));

    private static Response Send<T>(RequestHandler handler, OperationType operation, T payload) =>
        handler.Handle(JsonSerializer.Serialize(new Request
        {
            Operation = operation, Payload = JsonSerializer.SerializeToElement(payload)
        }));

    private void Execute(string sql) => _database.Execute(sql);

    private void FailPayment(string operation) => Execute($"""
        CREATE FUNCTION fail_payment() RETURNS trigger LANGUAGE plpgsql AS $$
        BEGIN
            RAISE EXCEPTION 'test failure';
        END;
        $$;
        CREATE TRIGGER fail_payment BEFORE {operation} ON payments
        FOR EACH ROW EXECUTE FUNCTION fail_payment();
        """);

    public void Dispose() => _database.Dispose();
}
