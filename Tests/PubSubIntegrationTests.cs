using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using CarRentalSystem.Client;
using CarRentalSystem.Server;
using CarRentalSystem.Server.Infrastructure;
using CarRentalSystem.Server.Storage;
using CarRentalSystem.Shared.Models;
using CarRentalSystem.Shared.Protocol;
using Xunit;

namespace CarRentalSystem.Tests;

public class PubSubIntegrationTests
{
    [Fact]
    public async Task ServerProcess_AcceptsDemoCommandsAndStopsCleanly()
    {
        using var primary = new PostgresTestDatabase();
        using var replica = new PostgresTestDatabase();
        var start = new ProcessStartInfo("dotnet")
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true
        };
        start.ArgumentList.Add(typeof(RentalServer).Assembly.Location);
        start.Environment["PRIMARY_CONNECTION_STRING"] = primary.ConnectionString;
        start.Environment["REPLICA_CONNECTION_STRING"] = replica.ConnectionString;
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var errors = process.StandardError.ReadToEndAsync();
        try
        {
            await process.StandardInput.WriteLineAsync(string.Join('\n', new[]
            {
                "status", "add AuditService", "analytics", "down Broker1", "status", "up Broker1", "stats", "wait", "quit"
            }));
            process.StandardInput.Close();
            await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(15));
            var log = await output;
            Assert.True(process.ExitCode == 0, log + await errors);
            Assert.Contains("SUBSCRIBE: AuditService; RentalCreated", log);
            Assert.Contains("SUBSCRIBE: AnalyticsService; CarReturned", log);
            Assert.Contains("Broker1 -> UNAVAILABLE", log);
            Assert.Contains("Broker1 -> AVAILABLE", log);
            Assert.Contains("PubSub -> IDLE", log);
            Assert.DoesNotContain("Console -> ERROR", log);
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                await process.WaitForExitAsync();
            }
        }
    }

    [Fact]
    public async Task DomainOperations_PublishCommittedSnapshotsOfAllThreeTypes()
    {
        using var primary = new PostgresTestDatabase();
        using var replica = new PostgresTestDatabase();
        var storage = new ReplicatedRentalStorage(primary.Repository, replica.Repository);
        Assert.True(storage.Initialize());
        var business = new RentalBusinessLogic(storage, TimeSpan.Zero);
        var handler = new RequestHandler(business);
        var events = new List<RentalEvent>();
        business.EventOccurred += rentalEvent =>
        {
            // Callback выполняется после завершения записей в обеих БД.
            Assert.NotNull(primary.Repository.Read(db => db.GetRental(rentalEvent.EntityId)));
            Assert.NotNull(replica.Repository.Read(db => db.GetRental(rentalEvent.EntityId)));
            events.Add(rentalEvent);
        };

        var create = CreateRequest("1", "1");
        var created = await Send(handler, create);
        Assert.True(created.Success, created.ErrorMessage);
        var firstId = created.Data!.Value.Deserialize<Rental>()!.Id;
        Assert.True((await Send(handler, new Request
        {
            ClientId = "1", Operation = OperationType.CancelRental,
            Payload = JsonSerializer.SerializeToElement(new CancelRentalPayload(firstId.ToString()))
        })).Success);

        var second = await Send(handler, CreateRequest("2", "2"));
        Assert.True(second.Success, second.ErrorMessage);
        var secondId = second.Data!.Value.Deserialize<Rental>()!.Id;
        Assert.True((await Send(handler, new Request
        {
            ClientId = "2", Operation = OperationType.ReturnCar,
            Payload = JsonSerializer.SerializeToElement(new ReturnCarPayload(secondId.ToString()))
        })).Success);

        Assert.Equal(new[] { RentalEventType.RentalCreated, RentalEventType.RentalCancelled, RentalEventType.RentalCreated, RentalEventType.CarReturned },
            events.Select(rentalEvent => rentalEvent.EventType));
        Assert.Equal(create.RequestId, events[0].RequestId);
        Assert.Equal("1", events[0].ClientId);
        Assert.Equal(RentalStatus.Reserved, events[0].Data.Deserialize<Rental>()!.Status);
        Assert.Equal(RentalStatus.Cancelled, events[1].Data.Deserialize<Rental>()!.Status);
        Assert.Equal(RentalStatus.Completed, events[3].Data.Deserialize<Rental>()!.Status);
    }

    [Fact]
    public async Task DatabaseRollback_DoesNotPublishEvent()
    {
        using var database = new PostgresTestDatabase();
        database.Execute("ALTER TABLE payments ADD CONSTRAINT reject_payment CHECK (amountcents < 0)");
        var business = new RentalBusinessLogic(new ReplicatedRentalStorage(database.Repository), TimeSpan.Zero);
        var count = 0;
        business.EventOccurred += _ => count++;
        var response = await Send(new RequestHandler(business), CreateRequest("1", "1"));
        Assert.False(response.Success);
        Assert.Equal(0, count);
        Assert.Empty(database.Repository.Read(db => db.GetRentals()));
    }

    [Fact]
    public async Task BrokerFailure_DoesNotUndoSuccessfulDomainOperation()
    {
        using var database = new PostgresTestDatabase();
        await using var broker = new Broker { IsAvailable = false };
        var publisher = new Publisher(broker);
        var business = new RentalBusinessLogic(new ReplicatedRentalStorage(database.Repository), TimeSpan.Zero);
        PublicationResult? publication = null;
        business.EventOccurred += rentalEvent => publication = publisher.Publish(rentalEvent);
        var handler = new RequestHandler(business);
        var response = await Send(handler, CreateRequest("1", "1"));
        Assert.True(response.Success, response.ErrorMessage);
        Assert.NotNull(publication);
        Assert.False(publication.Success);
        Assert.Single(database.Repository.Read(db => db.GetRentals()));
        Assert.True((await Send(handler, new Request
        {
            Operation = OperationType.SearchCar,
            Payload = JsonSerializer.SerializeToElement(new SearchCarPayload(null))
        })).Success);
    }

    [Fact]
    public async Task TwoTcpClients_PublishEventsAndInvalidRequestsDoNotStopServer()
    {
        using var database = new PostgresTestDatabase();
        await using var broker = new Broker();
        var events = new ConcurrentQueue<RentalEvent>();
        new Subscriber("Logger", (rentalEvent, _) =>
        {
            events.Enqueue(rentalEvent);
            return Task.CompletedTask;
        }).Subscribe(broker, Enum.GetValues<RentalEventType>());
        var publisher = new Publisher(broker);
        var business = new RentalBusinessLogic(new ReplicatedRentalStorage(database.Repository), TimeSpan.Zero);
        business.EventOccurred += rentalEvent => publisher.Publish(rentalEvent);
        var handler = new RequestHandler(business);
        Assert.False((await handler.HandleAsync("not json")).Success);
        Assert.False((await handler.HandleAsync("null")).Success);

        var port = UnusedPort();
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var server = new RentalServer(port, handler);
        var running = server.StartAsync(stop.Token);
        var first = new RentalClient("127.0.0.1", port, "1");
        var second = new RentalClient("127.0.0.1", port, "2");
        try
        {
            await Task.WhenAll(first.ConnectAsync(), second.ConnectAsync());
            var responses = await Task.WhenAll(
                first.SendAsync(CreateRequest("1", "1")),
                second.SendAsync(CreateRequest("2", "2")));
            Assert.All(responses, response => Assert.True(response.Success, response.ErrorMessage));
            await broker.WaitForIdleAsync(stop.Token);
            Assert.Equal(2, events.Count);
            Assert.Equal(new[] { "1", "2" }, events.Select(rentalEvent => rentalEvent.ClientId).Order());
            Assert.Equal(2, database.Repository.Read(db => db.GetRentals()).Count);

            var invalid = await first.SendAsync(CreateRequest("1", "bad-id"));
            Assert.False(invalid.Success);
            Assert.Equal(ErrorCode.InvalidInput, invalid.Error);
            Assert.Equal(2, events.Count);
        }
        finally
        {
            first.Disconnect();
            second.Disconnect();
            stop.Cancel();
            try { await running; }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        }
    }

    private static Request CreateRequest(string clientId, string carId) => new()
    {
        ClientId = clientId,
        Operation = OperationType.CreateRental,
        Payload = JsonSerializer.SerializeToElement(
            new CreateRentalPayload(carId, clientId, "01.02.2028", "03.02.2028"))
    };

    private static Task<Response> Send(RequestHandler handler, Request request) =>
        handler.HandleAsync(JsonSerializer.Serialize(request));

    private static int UnusedPort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }
}
