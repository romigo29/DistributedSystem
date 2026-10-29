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
        get { lock (_sync) return new Dictionary<RentalEventType, int>(_events); }
    }

    public IReadOnlyDictionary<string, int> Clients
    {
        get { lock (_sync) return new Dictionary<string, int>(_clients); }
    }

    public Task HandleAsync(RentalEvent rentalEvent, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_sync)
        {
            // При доставке как минимум один раз статистика не должна считать повторы.
            if (!_processed.Add(rentalEvent.EventId))
                return Task.CompletedTask;
            _events[rentalEvent.EventType] = _events.GetValueOrDefault(rentalEvent.EventType) + 1;
            _clients[rentalEvent.ClientId] = _clients.GetValueOrDefault(rentalEvent.ClientId) + 1;
        }
        ServerLog.Event("AnalyticsService", "COUNTED", rentalEvent);
        return Task.CompletedTask;
    }
}
