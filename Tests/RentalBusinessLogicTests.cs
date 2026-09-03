using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using CarRentalSystem.Client;
using CarRentalSystem.Server;
using CarRentalSystem.Server.Storage;
using CarRentalSystem.Shared.Models;
using CarRentalSystem.Shared.Protocol;
using Xunit;

namespace CarRentalSystem.Tests;

public class RentalBusinessLogicTests
{
    [Fact]
    public void CreateRental_ForAvailableCar_CreatesRentalAndReservesCar()
    {
        var repository = CreateSeededRepository();
        var handler = CreateHandler(repository);
        var request = new Request
        {
            Operation = OperationType.CreateRental,
            Payload = JsonSerializer.SerializeToElement(
                new CreateRentalPayload("1", "1", "2026-09-10", "2026-09-12"))
        };

        var response = handler.Handle(JsonSerializer.Serialize(request));

        Assert.True(response.Success);
        Assert.Equal(ErrorCode.None, response.Error);
        Assert.Single(repository.Rentals);
        Assert.Single(repository.Payments);
        Assert.False(repository.Cars.Single(car => car.Id == 1).IsAvailable);
        Assert.Equal(RentalStatus.Reserved, repository.Rentals.Single().Status);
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
                new CreateRentalPayload("not-a-number", "1", "2026-09-10", "2026-09-12"))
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

    private static InMemoryRepository CreateSeededRepository()
    {
        var repository = new InMemoryRepository();
        repository.SeedTestData();
        return repository;
    }

    private static RequestHandler CreateHandler(InMemoryRepository repository) =>
        new(new RentalBusinessLogic(repository));

    private static int GetUnusedTcpPort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }
}
