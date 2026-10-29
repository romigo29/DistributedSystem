using System.Collections.Concurrent;
using System.Text.Json;
using CarRentalSystem.Server.Infrastructure;
using CarRentalSystem.Shared.Models;
using Xunit;

namespace CarRentalSystem.Tests;

public class PubSubTests
{
    private static Broker CreateBroker(string name = "Broker1") =>
        new(name, TimeSpan.FromMilliseconds(15));

    private static RentalEvent Event(RentalEventType type = RentalEventType.RentalCreated,
        int entityId = 1, string clientId = "Client 1") =>
        new(type, entityId, DateTimeOffset.UtcNow,
            JsonSerializer.SerializeToElement(new Rental { Id = entityId, CustomerId = 1, CarId = 1 }))
        { ClientId = clientId, RequestId = Guid.NewGuid() };

    private static TaskCompletionSource Signal() =>
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    private static async Task Idle(Broker broker)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await broker.WaitForIdleAsync(timeout.Token);
    }

    [Fact]
    public void Event_ContainsDomainDataAndCorrelation()
    {
        var rentalEvent = Event(entityId: 42);
        rentalEvent.Validate();
        Assert.Equal(RentalEventType.RentalCreated, rentalEvent.EventType);
        Assert.Equal(42, rentalEvent.EntityId);
        Assert.Equal(42, rentalEvent.Data.GetProperty("Id").GetInt32());
        Assert.Equal("Client 1", rentalEvent.ClientId);
        Assert.NotEqual(Guid.Empty, rentalEvent.EventId);
        Assert.NotEqual(Guid.Empty, rentalEvent.RequestId);
        Assert.NotEqual(Event().EventId, rentalEvent.EventId);
        Assert.Equal(TimeSpan.Zero, rentalEvent.Timestamp.Offset);
    }

    [Theory]
    [InlineData(RentalEventType.RentalCreated)]
    [InlineData(RentalEventType.RentalCancelled)]
    [InlineData(RentalEventType.CarReturned)]
    public void EventType_JsonRoundTripPreservesNames(RentalEventType type)
    {
        var rentalEvent = Event(type);
        var json = JsonSerializer.Serialize(rentalEvent);
        using var document = JsonDocument.Parse(json);
        Assert.Equal(type.ToString(), document.RootElement.GetProperty("EventType").GetString());
        var restored = JsonSerializer.Deserialize<RentalEvent>(json)!;
        restored.Validate();
        Assert.Equal(type, restored.EventType);
        Assert.Equal(rentalEvent.EventId, restored.EventId);
    }

    [Fact]
    public void EventType_UnknownJsonNameIsRejected()
    {
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<RentalEventType>("\"Unknown\""));
        var unknown = JsonSerializer.Deserialize<RentalEventType>("999");
        Assert.Throws<ArgumentException>(() => (Event() with { EventType = unknown }).Validate());
    }

    [Theory]
    [InlineData(RentalEventType.RentalCreated)]
    [InlineData(RentalEventType.RentalCancelled)]
    [InlineData(RentalEventType.CarReturned)]
    public async Task Publish_DeliversEachSupportedType(RentalEventType type)
    {
        await using var broker = CreateBroker();
        RentalEvent? received = null;
        var subscriber = new Subscriber("Logger", (rentalEvent, _) =>
        {
            received = rentalEvent;
            return Task.CompletedTask;
        });
        subscriber.Subscribe(broker, type);
        var rentalEvent = Event(type);
        var result = new Publisher(broker).Publish(rentalEvent);
        Assert.True(result.Success, result.Message);
        Assert.Equal(broker.Name, result.BrokerName);
        await Idle(broker);
        Assert.NotNull(received);
        Assert.Equal(rentalEvent.EventId, received.EventId);
        Assert.Equal(type, received.EventType);
        Assert.Equal(0, broker.PendingCount);
    }

    [Fact]
    public async Task Subscribe_DeduplicatesAndFiltersRecipients()
    {
        await using var broker = CreateBroker();
        var received = new ConcurrentQueue<RentalEventType>();
        var subscriber = new Subscriber("Logger", (rentalEvent, _) =>
        {
            received.Enqueue(rentalEvent.EventType);
            return Task.CompletedTask;
        });
        subscriber.Subscribe(broker, RentalEventType.RentalCreated, RentalEventType.CarReturned);
        subscriber.Subscribe(broker, RentalEventType.RentalCreated);
        var otherCount = 0;
        new Subscriber("Other", (_, _) =>
        {
            Interlocked.Increment(ref otherCount);
            return Task.CompletedTask;
        }).Subscribe(broker, RentalEventType.RentalCancelled);

        var publisher = new Publisher(broker);
        Assert.True(publisher.Publish(Event()).Success);
        Assert.True(publisher.Publish(Event(RentalEventType.CarReturned)).Success);
        await Idle(broker);
        Assert.Equal(new[] { RentalEventType.RentalCreated, RentalEventType.CarReturned }, received.ToArray());
        Assert.Equal(0, otherCount);
    }

    [Fact]
    public async Task SubscriptionErrors_AreExplicit()
    {
        await using var broker = CreateBroker();
        Assert.Throws<ArgumentException>(() => broker.Subscribe(RentalEventType.RentalCreated, "Missing"));
        var subscriber = new Subscriber("Logger", (_, _) => Task.CompletedTask);
        broker.Register(subscriber);
        Assert.Throws<ArgumentException>(() => broker.Subscribe((RentalEventType)999, subscriber.Name));
        Assert.Throws<ArgumentException>(() => broker.Register(
            new Subscriber("Logger", (_, _) => Task.CompletedTask)));
        var result = new Publisher(broker).Publish(Event());
        Assert.False(result.Success);
        Assert.Contains("Нет подписчиков", result.Message);
        Assert.Equal(0, broker.PendingCount);
    }

    [Fact]
    public async Task SlowSubscriber_DoesNotBlockPublisherOrOtherSubscriber()
    {
        await using var broker = CreateBroker();
        var slowStarted = Signal();
        var releaseSlow = Signal();
        var fastCompleted = Signal();
        new Subscriber("Slow", async (_, cancellationToken) =>
        {
            slowStarted.TrySetResult();
            await releaseSlow.Task.WaitAsync(cancellationToken);
        }).Subscribe(broker, RentalEventType.RentalCreated);
        new Subscriber("Fast", (_, _) =>
        {
            fastCompleted.TrySetResult();
            return Task.CompletedTask;
        }).Subscribe(broker, RentalEventType.RentalCreated);

        Assert.True(new Publisher(broker).Publish(Event()).Success);
        await Task.WhenAll(slowStarted.Task, fastCompleted.Task).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(releaseSlow.Task.IsCompleted);
        Assert.True(broker.PendingCount >= 1);
        releaseSlow.SetResult();
        await Idle(broker);
    }

    [Fact]
    public async Task UnavailableSubscriber_KeepsEventUntilRecoveryWithoutBlockingOthers()
    {
        await using var broker = CreateBroker();
        var healthyReceived = Signal();
        var recoveredCount = 0;
        var broken = new Subscriber("Broken", (_, _) =>
        {
            Interlocked.Increment(ref recoveredCount);
            return Task.CompletedTask;
        }) { IsAvailable = false };
        broken.Subscribe(broker, RentalEventType.RentalCreated);
        new Subscriber("Healthy", (_, _) =>
        {
            healthyReceived.TrySetResult();
            return Task.CompletedTask;
        }).Subscribe(broker, RentalEventType.RentalCreated);

        Assert.True(new Publisher(broker).Publish(Event()).Success);
        await healthyReceived.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(0, recoveredCount);
        Assert.True(broker.PendingCount >= 1);
        broken.IsAvailable = true;
        await Idle(broker);
        Assert.Equal(1, recoveredCount);
    }

    [Fact]
    public async Task ProcessingException_IsRetriedAndBrokerContinuesWorking()
    {
        await using var broker = CreateBroker();
        var attempts = 0;
        new Subscriber("Flaky", (_, _) =>
        {
            if (Interlocked.Increment(ref attempts) <= 2)
                throw new InvalidOperationException("Ошибка обработчика");
            return Task.CompletedTask;
        }).Subscribe(broker, RentalEventType.RentalCreated);
        var publisher = new Publisher(broker);
        Assert.True(publisher.Publish(Event()).Success);
        await Idle(broker);
        Assert.Equal(3, attempts);
        Assert.True(publisher.Publish(Event(entityId: 2)).Success);
        await Idle(broker);
        Assert.Equal(4, attempts);
    }

    [Fact]
    public async Task SimulatedConnectionFailure_SucceedsOnThirdAttempt()
    {
        await using var broker = CreateBroker();
        var count = 0;
        var subscriber = new Subscriber("Flaky", (_, _) =>
        {
            count++;
            return Task.CompletedTask;
        });
        subscriber.FailNext(2);
        subscriber.Subscribe(broker, RentalEventType.RentalCreated);
        Assert.True(new Publisher(broker).Publish(Event()).Success);
        await Idle(broker);
        Assert.Equal(1, count);
    }

    [Fact]
    public async Task SeveralUnavailableSubscribers_DoNotBlockHealthySubscriber()
    {
        await using var broker = CreateBroker();
        var healthy = Signal();
        var first = new Subscriber("First", (_, _) => Task.CompletedTask) { IsAvailable = false };
        var second = new Subscriber("Second", (_, _) => Task.CompletedTask) { IsAvailable = false };
        first.Subscribe(broker, RentalEventType.RentalCreated);
        second.Subscribe(broker, RentalEventType.RentalCreated);
        new Subscriber("Healthy", (_, _) =>
        {
            healthy.TrySetResult();
            return Task.CompletedTask;
        }).Subscribe(broker, RentalEventType.RentalCreated);
        Assert.True(new Publisher(broker).Publish(Event()).Success);
        await healthy.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(broker.PendingCount >= 2);
        first.IsAvailable = second.IsAvailable = true;
        await Idle(broker);
    }

    [Fact]
    public async Task NewSubscriber_ReceivesFutureEventsWithSamePublisher()
    {
        await using var broker = CreateBroker();
        var original = new ConcurrentQueue<Guid>();
        new Subscriber("Logger", (rentalEvent, _) =>
        {
            original.Enqueue(rentalEvent.EventId);
            return Task.CompletedTask;
        }).Subscribe(broker, RentalEventType.RentalCreated);
        var publisher = new Publisher(broker);
        var before = Event();
        Assert.True(publisher.Publish(before).Success);
        await Idle(broker);

        var added = new ConcurrentQueue<Guid>();
        new Subscriber("AuditService", (rentalEvent, _) =>
        {
            added.Enqueue(rentalEvent.EventId);
            return Task.CompletedTask;
        }).Subscribe(broker, RentalEventType.RentalCreated);
        var after = Event(entityId: 2);
        Assert.True(publisher.Publish(after).Success);
        await Idle(broker);
        Assert.Equal(new[] { before.EventId, after.EventId }, original.ToArray());
        Assert.Equal(new[] { after.EventId }, added.ToArray());
    }

    [Fact]
    public async Task Publisher_UsesBackupWithoutDoubleDelivery()
    {
        await using var first = CreateBroker("Broker1");
        await using var second = CreateBroker("Broker2");
        var received = new ConcurrentQueue<Guid>();
        var subscriber = new Subscriber("Logger", (rentalEvent, _) =>
        {
            received.Enqueue(rentalEvent.EventId);
            return Task.CompletedTask;
        });
        subscriber.Subscribe(first, RentalEventType.RentalCreated);
        subscriber.Subscribe(second, RentalEventType.RentalCreated);
        var publisher = new Publisher(first, second);
        first.IsAvailable = false;
        Assert.Equal("Broker2", publisher.Publish(Event()).BrokerName);
        await Idle(second);
        first.IsAvailable = true;
        Assert.Equal("Broker1", publisher.Publish(Event(entityId: 2)).BrokerName);
        await Idle(first);
        Assert.Equal(2, received.Count);
        Assert.Equal(2, received.Distinct().Count());
    }

    [Fact]
    public async Task BrokerPause_PreservesAlreadyAcceptedEvents()
    {
        await using var broker = CreateBroker();
        var received = new ConcurrentQueue<int>();
        var subscriber = new Subscriber("Logger", (rentalEvent, _) =>
        {
            received.Enqueue(rentalEvent.EntityId);
            return Task.CompletedTask;
        }) { IsAvailable = false };
        subscriber.Subscribe(broker, RentalEventType.RentalCreated);
        Assert.True(new Publisher(broker).Publish(Event()).Success);
        Assert.True(new Publisher(broker).Publish(Event(entityId: 2)).Success);
        broker.IsAvailable = false;
        subscriber.IsAvailable = true;
        // Уже начатый вызов может завершиться, но следующая доставка ждёт восстановления Broker.
        Assert.True(broker.PendingCount >= 1);
        Assert.False(new Publisher(broker).Publish(Event(entityId: 3)).Success);
        broker.IsAvailable = true;
        await Idle(broker);
        Assert.Equal(new[] { 1, 2 }, received.ToArray());
    }

    [Fact]
    public async Task AllBrokersUnavailable_ReturnsFailureWithoutThrowing()
    {
        await using var first = CreateBroker("Broker1");
        await using var second = CreateBroker("Broker2");
        first.IsAvailable = second.IsAvailable = false;
        var result = new Publisher(first, second).Publish(Event());
        Assert.False(result.Success);
        Assert.Null(result.BrokerName);
        Assert.Contains("Broker1", result.Message);
        Assert.Contains("Broker2", result.Message);
    }

    [Fact]
    public async Task BrokerException_DoesNotPreventFailover()
    {
        await using var backup = CreateBroker();
        new Subscriber("Logger", (_, _) => Task.CompletedTask).Subscribe(backup, RentalEventType.RentalCreated);
        var result = new Publisher(new ThrowingBroker(), backup).Publish(Event());
        Assert.True(result.Success);
        await Idle(backup);
    }

    [Fact]
    public async Task InvalidEvent_IsRejectedBeforeEnqueue()
    {
        await using var broker = CreateBroker();
        var publisher = new Publisher(broker);
        var valid = Event();
        foreach (var invalid in new[]
        {
            valid with { EventType = (RentalEventType)999 }, valid with { EntityId = 0 },
            valid with { EventId = Guid.Empty }, valid with { Timestamp = default },
            valid with { Data = default }, valid with { Data = JsonSerializer.SerializeToElement("text") }
        })
            Assert.False(publisher.Publish(invalid).Success);
        Assert.False(publisher.Publish(null!).Success);
        Assert.Equal(0, broker.PendingCount);
    }

    [Fact]
    public async Task QueuedEvent_OwnsJsonSnapshot()
    {
        await using var broker = CreateBroker();
        var subscriber = new Subscriber("Logger", (rentalEvent, _) =>
        {
            Assert.Equal(42, rentalEvent.Data.GetProperty("Id").GetInt32());
            return Task.CompletedTask;
        }) { IsAvailable = false };
        subscriber.Subscribe(broker, RentalEventType.RentalCreated);
        using (var document = JsonDocument.Parse("{\"Id\":42}"))
            Assert.True(new Publisher(broker).Publish(Event() with { Data = document.RootElement }).Success);
        subscriber.IsAvailable = true;
        await Idle(broker);
    }

    [Fact]
    public async Task ConcurrentClients_KeepClientIdsAndDeliverEveryEvent()
    {
        await using var broker = CreateBroker();
        var analytics = new RentalAnalytics();
        new Subscriber("AnalyticsService", analytics.HandleAsync).Subscribe(broker, RentalEventType.RentalCreated);
        var publisher = new Publisher(broker);
        var results = await Task.WhenAll(Enumerable.Range(1, 40).Select(index => Task.Run(() =>
            publisher.Publish(Event(entityId: index, clientId: index % 2 == 0 ? "1" : "2")))));
        Assert.All(results, result => Assert.True(result.Success));
        await Idle(broker);
        Assert.Equal(40, analytics.Events[RentalEventType.RentalCreated]);
        Assert.Equal(20, analytics.Clients["1"]);
        Assert.Equal(20, analytics.Clients["2"]);
    }

    [Fact]
    public async Task Analytics_DeduplicatesWithoutChangingDomainData()
    {
        var analytics = new RentalAnalytics();
        var rentalEvent = Event();
        var originalData = rentalEvent.Data.GetRawText();
        await analytics.HandleAsync(rentalEvent, default);
        await analytics.HandleAsync(rentalEvent, default);
        Assert.Equal(1, analytics.Events[RentalEventType.RentalCreated]);
        Assert.Equal(originalData, rentalEvent.Data.GetRawText());
    }

    [Fact]
    public async Task Dispose_CancelsPendingRetries()
    {
        var broker = CreateBroker();
        new Subscriber("Offline", (_, _) => Task.CompletedTask) { IsAvailable = false }
            .Subscribe(broker, RentalEventType.RentalCreated);
        Assert.True(new Publisher(broker).Publish(Event()).Success);
        var idle = broker.WaitForIdleAsync();
        await broker.DisposeAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => idle);
        Assert.False(new Publisher(broker).Publish(Event()).Success);
    }

    [Fact]
    public async Task ConsoleCommands_ManageFailoverAndAddSubscribersAtRuntime()
    {
        await using var demo = new PubSubDemo();
        foreach (var name in new[] { "Logger", "CarService", "NotificationService" })
            Assert.True(await demo.ExecuteCommandAsync($"delay {name} 0"));
        Assert.True(await demo.ExecuteCommandAsync("add"));
        Assert.True(await demo.ExecuteCommandAsync("analytics"));
        Assert.True(await demo.ExecuteCommandAsync("subscribe AuditService CarReturned"));
        Assert.True(await demo.ExecuteCommandAsync("fail CarService 2"));
        Assert.True(await demo.ExecuteCommandAsync("down Broker1"));
        Assert.Equal("Broker2", demo.Publisher.Publish(Event()).BrokerName);
        Assert.True(await demo.ExecuteCommandAsync("wait"));
        Assert.True(await demo.ExecuteCommandAsync("stats"));
        Assert.True(await demo.ExecuteCommandAsync("status"));
        Assert.True(await demo.ExecuteCommandAsync("down Broker2"));
        Assert.False(demo.Publisher.Publish(Event()).Success);
        Assert.True(await demo.ExecuteCommandAsync("up Broker1"));
        Assert.Equal("Broker1", demo.Publisher.Publish(Event(entityId: 2)).BrokerName);
        Assert.True(await demo.ExecuteCommandAsync("wait"));
        Assert.False(await demo.ExecuteCommandAsync("quit"));
    }

    private sealed class ThrowingBroker : IEventBroker
    {
        public string Name => "Broken";
        public PublicationResult Publish(RentalEvent rentalEvent) => throw new IOException("Connection failed");
    }
}

// Настройка связей в тестах; рабочий Subscriber не зависит от Broker.
internal static class SubscriberTestSetup
{
    public static void Subscribe(this Subscriber subscriber, Broker broker,
        params RentalEventType[] eventTypes)
    {
        broker.Register(subscriber);
        foreach (var eventType in eventTypes)
            broker.Subscribe(eventType, subscriber.Name);
    }
}
