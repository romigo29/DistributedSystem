using CarRentalSystem.Shared.Models;

namespace CarRentalSystem.Server.Infrastructure;

public sealed class RentalAnalytics
{
    private readonly object _sync = new();
    private readonly HashSet<Guid> _processed = new();
    private readonly Dictionary<RentalEventType, int> _events = new();
    private readonly Dictionary<string, int> _clients = new();

    public IReadOnlyDictionary<RentalEventType, int> Events
    {
        get { lock (_sync) return _events.ToDictionary(); }
    }

    public IReadOnlyDictionary<string, int> Clients
    {
        get { lock (_sync) return _clients.ToDictionary(); }
    }

    public Task HandleAsync(RentalEvent rentalEvent, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_sync)
        {
            // При доставке как минимум один раз статистика не должна считать повторы.
            if (!_processed.Add(rentalEvent.EventId))
                return Task.CompletedTask;
            Increment(_events, rentalEvent.EventType);
            Increment(_clients, rentalEvent.ClientId);
        }
        return Task.CompletedTask;
    }

    private static void Increment<TKey>(Dictionary<TKey, int> counters, TKey key)
        where TKey : notnull => counters[key] = counters.GetValueOrDefault(key) + 1;
}
