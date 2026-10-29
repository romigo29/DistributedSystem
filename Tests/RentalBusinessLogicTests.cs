using System.Net;
using System.Net.Sockets;
using System.Diagnostics;
using System.Text.Json;
using CarRentalSystem.Client;
using CarRentalSystem.Server;
using CarRentalSystem.Server.Storage;
using CarRentalSystem.Shared.Models;
using CarRentalSystem.Shared.Protocol;
using Xunit;

namespace CarRentalSystem.Tests;

public class RentalBusinessLogicTests : IDisposable
{
    [Fact]
    public void Initialize_WhenCopiesDiffer_RestoresPrimaryFromReplica()
    {
        var primary = CreateSeededRepository();
        using var replicaDatabase = new PostgresTestDatabase();
        var replica = replicaDatabase.Repository;
        var replicaHandler = CreateHandler(replica);

        var response = SendCreateRental(
            replicaHandler, "Client 2", "1", "1", "01.05.2027", "02.05.2027");

        Assert.True(response.Success);
        Assert.Empty(primary.Read(db => db.GetRentals()));
        Assert.Single(replica.Read(db => db.GetRentals()));

        var storage = new ReplicatedRentalStorage(primary, replica);

        Assert.True(storage.Initialize());

        var primarySnapshot = primary.Read(
            db => db.ExportReplicationSnapshot());
        var replicaSnapshot = replica.Read(
            db => db.ExportReplicationSnapshot());

        Assert.Equal(
            JsonSerializer.Serialize(replicaSnapshot),
            JsonSerializer.Serialize(primarySnapshot));
    }

    [Fact]
    public void ReplaceReplicationSnapshot_RestoresDataAndIdentitySequences()
    {
        var repository = CreateSeededRepository();
        var initialSnapshot = repository.Read(
            db => db.ExportReplicationSnapshot());
        var handler = CreateHandler(repository);

        var firstResponse = SendCreateRental(
            handler, "Client 1", "1", "1", "01.01.2027", "02.01.2027");

        Assert.True(firstResponse.Success);
        Assert.Single(repository.Read(db => db.GetRentals()));

        repository.Write(db =>
        {
            db.ReplaceReplicationSnapshot(initialSnapshot);
            return true;
        });

        Assert.Empty(repository.Read(db => db.GetRentals()));
        Assert.Empty(repository.Read(db => db.GetPayments()));
        Assert.Equal(3, repository.Read(db => db.SearchCars(null)).Count);

        var secondResponse = SendCreateRental(
            handler, "Client 1", "1", "1", "01.01.2027", "02.01.2027");
        var restoredRental = secondResponse.Data!.Value.Deserialize<Rental>();

        Assert.True(secondResponse.Success);
        Assert.NotNull(restoredRental);
        Assert.Equal(1, restoredRental.Id);
    }

    [Fact]
    public void CreateRental_ForAvailableCar_CreatesRentalWithoutChangingCarAvailabilityFlag()
    {
        var repository = CreateSeededRepository();
        var handler = CreateHandler(repository);
        var request = new Request
        {
            Operation = OperationType.CreateRental,
            Payload = JsonSerializer.SerializeToElement(
                new CreateRentalPayload("1", "1", "10.09.2026", "12.09.2026"))
        };

        var response = handler.Handle(JsonSerializer.Serialize(request));

        Assert.True(response.Success);
        Assert.Equal(ErrorCode.None, response.Error);
        Assert.Single(repository.Read(db => db.GetRentals()));
        Assert.Single(repository.Read(db => db.GetPayments()));
        Assert.True(repository.Read(db => db.SearchCars(null)).Single(car => car.Id == 1).IsAvailable);
        Assert.Equal(RentalStatus.Reserved, repository.Read(db => db.GetRentals()).Single().Status);
    }

    [Fact]
    public void CreateRental_ForSameCarOutsideExistingPeriod_CreatesSecondRental()
    {
        var repository = CreateSeededRepository();
        var handler = CreateHandler(repository);

        var firstResponse = SendCreateRental(
            handler, "Client 1", "1", "1", "01.12.2026", "14.12.2026");
        var secondResponse = SendCreateRental(
            handler, "Client 2", "1", "2", "15.12.2026", "20.12.2026");

        Assert.True(firstResponse.Success);
        Assert.True(secondResponse.Success);
        Assert.Equal(2, repository.Read(db => db.GetRentals()).Count);
    }

    [Fact]
    public void CreateRental_ForSameCarWithOverlappingPeriod_ReturnsInvalidInputError()
    {
        var repository = CreateSeededRepository();
        var handler = CreateHandler(repository);

        var firstResponse = SendCreateRental(
            handler, "Client 1", "1", "1", "01.12.2026", "14.12.2026");
        var secondResponse = SendCreateRental(
            handler, "Client 2", "1", "2", "14.12.2026", "20.12.2026");

        Assert.True(firstResponse.Success);
        Assert.False(secondResponse.Success);
        Assert.Equal(ErrorCode.InvalidInput, secondResponse.Error);
        Assert.Contains("выбранный период", secondResponse.ErrorMessage);
        Assert.Single(repository.Read(db => db.GetRentals()));
    }

    [Fact]
    public void CreateRental_WithDateNotInDdMmYyyyFormat_ReturnsInvalidInputError()
    {
        var handler = CreateHandler(CreateSeededRepository());

        var response = SendCreateRental(
            handler, "Client 1", "1", "1", "2026-09-14", "2026-12-14");

        Assert.False(response.Success);
        Assert.Equal(ErrorCode.InvalidInput, response.Error);
        Assert.Contains("диапазон дат", response.ErrorMessage);
    }

    [Fact]
    public void CreateRental_OneClient_ProcessesRequestNormally()
    {
        var repository = CreateSeededRepository();
        var handler = CreateHandler(repository);

        var response = SendCreateRental(
            handler, "Client 1", "1", "1", "01.02.2027", "02.02.2027");

        Assert.True(response.Success);
        Assert.Single(repository.Read(db => db.GetRentals()));
        Assert.Single(repository.Read(db => db.GetPayments()));
    }

    [Fact]
    public async Task CreateRental_TwoClients_ServerProcessesBothRequests()
    {
        var repository = CreateSeededRepository();
        var handler = CreateHandler(repository);

        var first = SendCreateRentalAsync(
            handler, "Client 1", "1", "1", "01.02.2027", "02.02.2027");
        var second = SendCreateRentalAsync(
            handler, "Client 2", "2", "2", "01.02.2027", "02.02.2027");

        var responses = await Task.WhenAll(first, second);

        Assert.All(responses, response => Assert.True(response.Success));
        Assert.Equal(2, repository.Read(db => db.GetRentals()).Count);
        Assert.Equal(2, repository.Read(db => db.GetPayments()).Count);
        Assert.Contains(repository.Read(db => db.GetRentals()), rental => rental.CarId == 1 && rental.CustomerId == 1);
        Assert.Contains(repository.Read(db => db.GetRentals()), rental => rental.CarId == 2 && rental.CustomerId == 2);
    }

    [Fact]
    public async Task CreateRental_SecondClientStartsBeforeFirstClientFinishes()
    {
        var repository = CreateSeededRepository();
        var delay = TimeSpan.FromSeconds(10);
        var handler = CreateHandler(repository, delay);
        var firstStarted = new TaskCompletionSource<TimeSpan>(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondStarted = new TaskCompletionSource<TimeSpan>(TaskCreationOptions.RunContinuationsAsynchronously);
        var stopwatch = Stopwatch.StartNew();

        handler.CreateRentalProcessingStarted += request =>
        {
            if (request.ClientId == "Client 1")
            {
                firstStarted.TrySetResult(stopwatch.Elapsed);
            }
            else if (request.ClientId == "Client 2")
            {
                secondStarted.TrySetResult(stopwatch.Elapsed);
            }
        };

        var first = CompleteWithTimestampAsync(
            SendCreateRentalAsync(handler, "Client 1", "1", "1", "01.03.2027", "03.03.2027"), stopwatch);
        var firstStartedAt = await firstStarted.Task.WaitAsync(TimeSpan.FromSeconds(1));

        var second = CompleteWithTimestampAsync(
            SendCreateRentalAsync(handler, "Client 2", "2", "2", "01.03.2027", "03.03.2027"), stopwatch);
        var secondStartedAt = await secondStarted.Task.WaitAsync(TimeSpan.FromSeconds(1));

        var results = await Task.WhenAll(first, second);

        Assert.All(results, result => Assert.True(result.Response.Success));
        Assert.True(secondStartedAt > firstStartedAt);
        Assert.True(secondStartedAt < results[0].CompletedAt,
            "Client 2 должен начать обработку до завершения Client 1.");
        Assert.True(results[0].CompletedAt - firstStartedAt >= delay - TimeSpan.FromSeconds(1));
    }

    [Fact]
    public async Task CreateRental_OneAvailableCar_TwoConcurrentRequestsReserveOnlyOnce()
    {
        var repository = CreateSeededRepository();
        var handler = CreateHandler(repository, TimeSpan.FromMilliseconds(250));
        var firstStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        handler.CreateRentalProcessingStarted += request =>
        {
            if (request.ClientId == "Client 1")
            {
                firstStarted.TrySetResult();
            }
            else if (request.ClientId == "Client 2")
            {
                secondStarted.TrySetResult();
            }
        };

        var first = SendCreateRentalAsync(
            handler, "Client 1", "1", "1", "01.04.2027", "03.04.2027");
        await firstStarted.Task.WaitAsync(TimeSpan.FromSeconds(1));

        var second = SendCreateRentalAsync(
            handler, "Client 2", "1", "2", "01.04.2027", "03.04.2027");
        await secondStarted.Task.WaitAsync(TimeSpan.FromSeconds(1));

        var responses = await Task.WhenAll(first, second);

        Assert.Single(responses, response => response.Success);
        Assert.Single(responses, response => !response.Success && response.Error == ErrorCode.InvalidInput);
        Assert.Single(repository.Read(db => db.GetRentals()));
        Assert.Single(repository.Read(db => db.GetPayments()));
        Assert.All(repository.Read(db => db.GetRentals()), rental => Assert.Equal(1, rental.CarId));
        Assert.All(repository.Read(db => db.GetRentals()), rental => Assert.Equal(RentalStatus.Reserved, rental.Status));
        Assert.True(repository.Read(db => db.SearchCars(null)).Single(car => car.Id == 1).IsAvailable);
    }

    [Fact]
    public void Handle_UnknownOperation_ReturnsUnknownOperationError()
    {
        var handler = CreateHandler(CreateSeededRepository());
        var request = new Request
        {
            Operation = (OperationType)999,
            Payload = JsonSerializer.SerializeToElement(new { })
        };

        var response = handler.Handle(JsonSerializer.Serialize(request));

        Assert.False(response.Success);
        Assert.Equal(ErrorCode.UnknownOperation, response.Error);
        Assert.Equal(request.RequestId, response.RequestId);
    }

    [Fact]
    public void CreateRental_WithInvalidCarId_ReturnsInvalidInputError()
    {
        var handler = CreateHandler(CreateSeededRepository());
        var request = new Request
        {
            Operation = OperationType.CreateRental,
            Payload = JsonSerializer.SerializeToElement(
                new CreateRentalPayload("not-a-number", "1", "10.09.2026", "12.09.2026"))
        };

        var response = handler.Handle(JsonSerializer.Serialize(request));

        Assert.False(response.Success);
        Assert.Equal(ErrorCode.InvalidInput, response.Error);
        Assert.Contains("CarId", response.ErrorMessage);
    }

    [Fact]
    public async Task ConnectAsync_WhenServerIsUnavailable_ThrowsSocketException()
    {
        var port = GetUnusedTcpPort();
        var client = new RentalClient(IPAddress.Loopback.ToString(), port);

        try
        {
            await Assert.ThrowsAsync<SocketException>(() => client.ConnectAsync());
        }
        finally
        {
            client.Disconnect();
        }
    }

    private readonly PostgresTestDatabase _database = new();

    public void Dispose() => _database.Dispose();

    private PostgresRentalRepository CreateSeededRepository() => _database.Repository;

    private static RequestHandler CreateHandler(
        PostgresRentalRepository repository,
        TimeSpan? raceConditionDelay = null) =>
        new(new RentalBusinessLogic(
            new ReplicatedRentalStorage(repository),
            raceConditionDelay ?? TimeSpan.Zero));

    private static Response SendCreateRental(
        RequestHandler handler,
        string clientId,
        string carId,
        string customerId,
        string startDate,
        string endDate)
    {
        var request = new Request
        {
            ClientId = clientId,
            Operation = OperationType.CreateRental,
            Payload = JsonSerializer.SerializeToElement(
                new CreateRentalPayload(carId, customerId, startDate, endDate))
        };

        return handler.Handle(JsonSerializer.Serialize(request));
    }

    private static Task<Response> SendCreateRentalAsync(
        RequestHandler handler,
        string clientId,
        string carId,
        string customerId,
        string startDate,
        string endDate)
    {
        var request = new Request
        {
            ClientId = clientId,
            Operation = OperationType.CreateRental,
            Payload = JsonSerializer.SerializeToElement(
                new CreateRentalPayload(carId, customerId, startDate, endDate))
        };

        return handler.HandleAsync(JsonSerializer.Serialize(request));
    }

    private static async Task<TimedResponse> CompleteWithTimestampAsync(
        Task<Response> responseTask,
        Stopwatch stopwatch) =>
        new(await responseTask, stopwatch.Elapsed);

    private sealed record TimedResponse(Response Response, TimeSpan CompletedAt);

    private static int GetUnusedTcpPort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }
}
