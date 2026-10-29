using System.Collections.Concurrent;
using System.Text.Json;
using CarRentalSystem.Shared.Models;

namespace CarRentalSystem.Server.Infrastructure;

// Настройка приложения и команды для экспериментов из задания.
public sealed class PubSubDemo : IAsyncDisposable
{
    private readonly Broker[] _brokers = [new("Broker1"), new("Broker2")];
    private readonly Dictionary<string, Subscriber> _subscribers = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<int, (DateTimeOffset Time, RentalStatus Status)> _rentalStates = new();
    private readonly RentalAnalytics _analytics = new();
    private int _notifications;

    public Publisher Publisher { get; }

    public PubSubDemo()
    {
        Publisher = new Publisher(_brokers);
        AddSubscriber(new Subscriber("Logger", (rentalEvent, _) =>
        {
            ServerLog.Event("Logger", "RECEIVED", rentalEvent, rentalEvent.Data.GetRawText());
            return Task.CompletedTask;
        }, TimeSpan.FromSeconds(1)), Enum.GetValues<RentalEventType>());

        AddSubscriber(new Subscriber("CarService", (rentalEvent, _) =>
        {
            var rental = rentalEvent.Data.Deserialize<Rental>()
                ?? throw new ArgumentException("Не удалось прочитать аренду.");
            var state = (Time: rentalEvent.Timestamp, Status: rental.Status);
            _rentalStates.AddOrUpdate(rental.Id, state,
                (_, current) => state.Time >= current.Time ? state : current);
            ServerLog.Event("CarService", "PROJECTION_UPDATED", rentalEvent, $"Status={rental.Status}");
            return Task.CompletedTask;
        }, TimeSpan.FromSeconds(3)), Enum.GetValues<RentalEventType>());

        AddSubscriber(new Subscriber("NotificationService", (rentalEvent, _) =>
        {
            Interlocked.Increment(ref _notifications);
            ServerLog.Event("NotificationService", "NOTIFIED", rentalEvent,
                $"Уведомление клиенту: аренда №{rentalEvent.EntityId}, {rentalEvent.EventType}");
            return Task.CompletedTask;
        }, TimeSpan.FromSeconds(2)), RentalEventType.RentalCreated, RentalEventType.RentalCancelled);
    }

    private void AddSubscriber(Subscriber subscriber, params RentalEventType[] eventTypes)
    {
        _subscribers.Add(subscriber.Name, subscriber);
        foreach (var broker in _brokers)
        {
            broker.Register(subscriber);
            foreach (var eventType in eventTypes)
                broker.Subscribe(eventType, subscriber.Name);
        }
    }

    public async Task RunConsoleAsync(CancellationToken cancellationToken)
    {
        WriteHelp();
        while (!cancellationToken.IsCancellationRequested)
        {
            var line = await Task.Run(Console.ReadLine).WaitAsync(cancellationToken);
            if (line is null)
            {
                await Task.Delay(Timeout.Infinite, cancellationToken);
                return;
            }
            if (!await ExecuteCommandAsync(line, cancellationToken)) return;
        }
    }

    public async Task<bool> ExecuteCommandAsync(string line, CancellationToken cancellationToken = default)
    {
        var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length == 0) return true;
        try
        {
            switch (parts[0].ToLowerInvariant())
            {
                case "help":
                    WriteHelp();
                    break;
                case "status":
                    foreach (var broker in _brokers)
                        ServerLog.Write(broker.Name, broker.IsAvailable ? "AVAILABLE" : "UNAVAILABLE",
                            $"Pending={broker.PendingCount}");
                    foreach (var subscriber in _subscribers.Values)
                        ServerLog.Write(subscriber.Name, subscriber.IsAvailable ? "AVAILABLE" : "UNAVAILABLE",
                            $"DelayMs={subscriber.Delay.TotalMilliseconds:F0}");
                    break;
                case "up" or "down" when parts.Length == 2:
                    var available = parts[0].Equals("up", StringComparison.OrdinalIgnoreCase);
                    var targetBroker = _brokers.FirstOrDefault(broker =>
                        broker.Name.Equals(parts[1], StringComparison.OrdinalIgnoreCase));
                    if (targetBroker is not null) targetBroker.IsAvailable = available;
                    else
                    {
                        var subscriber = FindSubscriber(parts[1]);
                        subscriber.IsAvailable = available;
                        ServerLog.Write(subscriber.Name, available ? "AVAILABLE" : "UNAVAILABLE");
                    }
                    break;
                case "fail" when parts.Length == 3 && int.TryParse(parts[2], out var attempts):
                    FindSubscriber(parts[1]).FailNext(attempts);
                    ServerLog.Write(parts[1], "FAIL_NEXT", $"Attempts={attempts}");
                    break;
                case "delay" when parts.Length == 3 && int.TryParse(parts[2], out var milliseconds):
                    FindSubscriber(parts[1]).Delay = TimeSpan.FromMilliseconds(milliseconds);
                    ServerLog.Write(parts[1], "DELAY", $"Ms={milliseconds}");
                    break;
                case "add":
                    if (_subscribers.ContainsKey("AuditService"))
                        throw new ArgumentException("AuditService уже подключён.");
                    AddSubscriber(new Subscriber("AuditService", (rentalEvent, _) =>
                    {
                        ServerLog.Event("AuditService", "AUDITED", rentalEvent,
                            $"CreatedAt={rentalEvent.Timestamp:O}");
                        return Task.CompletedTask;
                    }), RentalEventType.RentalCreated);
                    break;
                case "analytics":
                    if (_subscribers.ContainsKey("AnalyticsService"))
                        throw new ArgumentException("AnalyticsService уже подключён.");
                    AddSubscriber(new Subscriber("AnalyticsService", _analytics.HandleAsync),
                        Enum.GetValues<RentalEventType>());
                    break;
                case "subscribe" when parts.Length == 3:
                    var target = FindSubscriber(parts[1]);
                    if (!Enum.GetNames<RentalEventType>().Contains(parts[2]))
                        throw new ArgumentException($"Неизвестный тип события: '{parts[2]}'.");
                    var eventType = Enum.Parse<RentalEventType>(parts[2]);
                    foreach (var broker in _brokers) broker.Subscribe(eventType, target.Name);
                    break;
                case "stats":
                    ServerLog.Write("CarService", "STATES", string.Join(", ",
                        _rentalStates.OrderBy(pair => pair.Key).Select(pair => $"{pair.Key}:{pair.Value.Status}")));
                    ServerLog.Write("NotificationService", "TOTAL", $"{Volatile.Read(ref _notifications)}");
                    ServerLog.Write("AnalyticsService", "EVENTS", string.Join(", ",
                        _analytics.Events.OrderBy(pair => pair.Key).Select(pair => $"{pair.Key}={pair.Value}")));
                    ServerLog.Write("AnalyticsService", "CLIENTS", string.Join(", ",
                        _analytics.Clients.OrderBy(pair => pair.Key).Select(pair => $"{pair.Key}={pair.Value}")));
                    break;
                case "wait":
                    using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
                    {
                        timeout.CancelAfter(TimeSpan.FromSeconds(30));
                        try
                        {
                            await Task.WhenAll(_brokers.Select(broker => broker.WaitForIdleAsync(timeout.Token)));
                            ServerLog.Write("PubSub", "IDLE", "Все принятые события обработаны.");
                        }
                        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                        {
                            ServerLog.Write("PubSub", "PENDING", "Ожидание 30 с истекло; проверьте status и включите компоненты.");
                        }
                    }
                    break;
                case "quit":
                    return false;
                default:
                    throw new ArgumentException("Неизвестная команда или параметры. Введите help.");
            }
        }
        catch (ArgumentException exception)
        {
            ServerLog.Write("Console", "ERROR", exception.Message);
        }
        return true;
    }

    private Subscriber FindSubscriber(string name) =>
        _subscribers.TryGetValue(name, out var subscriber) ? subscriber
            : throw new ArgumentException($"Subscriber '{name}' не зарегистрирован.");

    private static void WriteHelp() => ServerLog.Write(
        "Команды: help | status | up/down <имя> | fail <Subscriber> <число ошибок> | " +
        "delay <Subscriber> <мс> | add | analytics | subscribe <Subscriber> <EventType> | stats | wait | quit");

    public async ValueTask DisposeAsync()
    {
        foreach (var broker in _brokers) await broker.DisposeAsync();
    }
}
