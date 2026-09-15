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

public class RentalBusinessLogicTests
{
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
        Assert.Single(repository.Rentals);
        Assert.Single(repository.Payments);
        Assert.True(repository.Cars.Single(car => car.Id == 1).IsAvailable);
        Assert.Equal(RentalStatus.Reserved, repository.Rentals.Single().Status);
    }

    [Fact]
    public void CreateRental_ForSameCarOutsideExistingPeriod_CreatesSecondRental()
    {
        var repository = CreateSeededRepository();
        var handler = CreateHandler(repository);

        var firstResponse = SendCreateRental(
            handler, "1", "1", "01.12.2026", "14.12.2026");
        var secondResponse = SendCreateRental(
            handler, "1", "2", "15.12.2026", "20.12.2026");

        Assert.True(firstResponse.Success);
        Assert.True(secondResponse.Success);
        Assert.Equal(2, repository.Rentals.Count);
    }

    [Fact]
    public void CreateRental_ForSameCarWithOverlappingPeriod_ReturnsInvalidInputError()
    {
        var repository = CreateSeededRepository();
        var handler = CreateHandler(repository);

        var firstResponse = SendCreateRental(
            handler, "1", "1", "01.12.2026", "14.12.2026");
        var secondResponse = SendCreateRental(
            handler, "1", "2", "14.12.2026", "20.12.2026");

        Assert.True(firstResponse.Success);
        Assert.False(secondResponse.Success);
        Assert.Equal(ErrorCode.InvalidInput, secondResponse.Error);
        Assert.Contains("выбранный период", secondResponse.ErrorMessage);
        Assert.Single(repository.Rentals);
    }

    [Fact]
    public void CreateRental_WithDateNotInDdMmYyyyFormat_ReturnsInvalidInputError()
    {
        var handler = CreateHandler(CreateSeededRepository());

        var response = SendCreateRental(
            handler, "1", "1", "2026-09-14", "2026-12-14");

        Assert.False(response.Success);
        Assert.Equal(ErrorCode.InvalidInput, response.Error);
        Assert.Contains("диапазон дат", response.ErrorMessage);
    }

    [Fact]
    public async Task CreateRental_TwoClientsProcessRequestsInParallel()
    {
        var repository = CreateSeededRepository();
        var handler = CreateHandler(repository, TimeSpan.FromMilliseconds(150));
        var stopwatch = Stopwatch.StartNew();

        var first = SendCreateRentalAsync(
            handler, "1", "1", "01.02.2027", "02.02.2027");
        var second = SendCreateRentalAsync(
            handler, "2", "2", "01.02.2027", "02.02.2027");

        var responses = await Task.WhenAll(first, second);
        stopwatch.Stop();

        Assert.All(responses, response => Assert.True(response.Success));
        Assert.True(stopwatch.Elapsed < TimeSpan.FromMilliseconds(260));
    }

    [Fact]
    public async Task CreateRental_TwoConcurrentBookingsForOneCar_ExposesRaceCondition()
    {
        var repository = CreateSeededRepository();
        var handler = CreateHandler(repository, TimeSpan.FromMilliseconds(100));

        var first = SendCreateRentalAsync(
            handler, "1", "1", "01.03.2027", "03.03.2027");
        var second = SendCreateRentalAsync(
            handler, "1", "2", "01.03.2027", "03.03.2027");

        var responses = await Task.WhenAll(first, second);

        Assert.All(responses, response => Assert.True(response.Success));
        Assert.Equal(2, repository.Rentals.Count);
        Assert.All(repository.Rentals, rental => Assert.Equal(1, rental.CarId));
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

    private static InMemoryRepository CreateSeededRepository()
    {
        var repository = new InMemoryRepository();
        repository.SeedTestData();
        return repository;
    }

    private static RequestHandler CreateHandler(
        InMemoryRepository repository,
        TimeSpan? raceConditionDelay = null) =>
        new(new RentalBusinessLogic(repository, raceConditionDelay ?? TimeSpan.Zero));

    private static Response SendCreateRental(
        RequestHandler handler,
        string carId,
        string customerId,
        string startDate,
        string endDate)
    {
        var request = new Request
        {
            Operation = OperationType.CreateRental,
            Payload = JsonSerializer.SerializeToElement(
                new CreateRentalPayload(carId, customerId, startDate, endDate))
        };

        return handler.Handle(JsonSerializer.Serialize(request));
    }

    private static Task<Response> SendCreateRentalAsync(
        RequestHandler handler,
        string carId,
        string customerId,
        string startDate,
        string endDate)
    {
        var request = new Request
        {
            Operation = OperationType.CreateRental,
            Payload = JsonSerializer.SerializeToElement(
                new CreateRentalPayload(carId, customerId, startDate, endDate))
        };

        return handler.HandleAsync(JsonSerializer.Serialize(request));
    }

    private static int GetUnusedTcpPort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }
}
