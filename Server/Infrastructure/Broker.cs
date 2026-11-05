using System.Threading.Channels;
using CarRentalSystem.Shared.Models;

namespace CarRentalSystem.Server.Infrastructure;

public interface IEventBroker
{
	string Name { get; }
	PublicationResult Publish(RentalEvent rentalEvent);
}

public sealed record PublicationResult(bool Success, string? BrokerName, string Message);


public sealed class Broker : IEventBroker, IAsyncDisposable
{
    private readonly object _sync = new();
    private readonly Dictionary<string, Subscription> _subscribers = new(StringComparer.OrdinalIgnoreCase);
    private readonly CancellationTokenSource _stop = new();
    private readonly TimeSpan _retryDelay;
    private TaskCompletionSource _idle = CompletedSource();
    private bool _available = true;
    private bool _disposed;
    private int _pending;

    public string Name { get; }

    public bool IsAvailable
    {
        get { lock (_sync) return _available && !_disposed; }
        set
        {
            lock (_sync)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                _available = value;
            }
            ServerLog.Write(Name, value ? "AVAILABLE" : "UNAVAILABLE");
        }
    }

    public int PendingCount { get { lock (_sync) return _pending; } }

    public Broker(string name = "Broker1", TimeSpan? retryDelay = null)
    {
        Name = name;
        _retryDelay = retryDelay ?? TimeSpan.FromSeconds(1);
        if (_retryDelay <= TimeSpan.Zero || _retryDelay.TotalMilliseconds > int.MaxValue)
            throw new ArgumentOutOfRangeException(nameof(retryDelay));
    }

    public void Register(Subscriber subscriber)
    {
        lock (_sync)
        {
            if (_subscribers.TryGetValue(subscriber.Name, out var existing))
            {
                if (!ReferenceEquals(existing.Subscriber, subscriber))
                    throw new ArgumentException($"Имя {subscriber.Name} уже зарегистрировано");
                return;
            }

            var subscription = new Subscription(subscriber);
            _subscribers.Add(subscriber.Name, subscription);
            subscription.Worker = Task.Run(() => RunAsync(subscription, _stop.Token));
        }
        ServerLog.Write(Name, "REGISTER", subscriber.Name);
    }

    public void Subscribe(RentalEventType eventType, string subscriberName)
    {
        if (!Enum.IsDefined(eventType))
            throw new ArgumentException($"Неизвестный тип события: '{eventType}'.");

        lock (_sync)
        {
            if (!_subscribers.TryGetValue(subscriberName, out var subscription))
                throw new ArgumentException($"Subscriber '{subscriberName}' не зарегистрирован.");
            subscription.EventTypes.Add(eventType);
        }
        ServerLog.Write(Name, "SUBSCRIBE", $"{subscriberName}; {eventType}");
    }

    public PublicationResult Publish(RentalEvent rentalEvent)
    {

        lock (_sync)
        {
            if (_disposed || !_available)
                return new PublicationResult(false, Name, "Broker недоступен.");

            var recipients = _subscribers.Values
                .Where(subscription => subscription.EventTypes.Contains(rentalEvent.EventType))
                .ToArray();

            if (recipients.Length == 0)
                return new PublicationResult(false, Name, "Нет подписчиков на этот тип события.");

            var snapshot = rentalEvent with { Data = rentalEvent.Data.Clone() };
            if (_pending == 0)
                _idle = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _pending += recipients.Length;

            foreach (var recipient in recipients)
                recipient.Queue.Writer.TryWrite(snapshot);

            return new PublicationResult(true, Name, $"Событие принято; получателей: {recipients.Length}.");
        }
    }

    public Task WaitForIdleAsync(CancellationToken cancellationToken = default)
    {
        lock (_sync) return _idle.Task.WaitAsync(cancellationToken);
    }

    private async Task RunAsync(Subscription subscription, CancellationToken cancellationToken)
    {
        try
        {
            await foreach (var rentalEvent in subscription.Queue.Reader.ReadAllAsync(cancellationToken))
            {
                await DeliverAsync(subscription.Subscriber, rentalEvent, cancellationToken);
                MarkDeliveryCompleted();
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        
        }
    }

    private void MarkDeliveryCompleted()
    {
        lock (_sync)
        {
            if (--_pending == 0)
                _idle.TrySetResult();
        }
    }

    private async Task DeliverAsync(Subscriber subscriber, RentalEvent rentalEvent,
        CancellationToken cancellationToken)
    {
        var failureLogged = false;

        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!IsAvailable)
            {
                await Task.Delay(_retryDelay, cancellationToken);
                continue;
            }

            try
            {
                await subscriber.HandleAsync(rentalEvent, cancellationToken);
                ServerLog.Event(rentalEvent, Name, subscriber.Name, "SUCCESS");
                return;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception)
            {
                if (!failureLogged)
                {
                    ServerLog.Event(rentalEvent, Name, subscriber.Name, "FAILED", exception.Message);
                    failureLogged = true;
                }
                await Task.Delay(_retryDelay, cancellationToken);
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        Task[] workers;
        lock (_sync)
        {
            if (_disposed) return;
            _disposed = true;
            foreach (var subscription in _subscribers.Values)
                subscription.Queue.Writer.TryComplete();
            workers = _subscribers.Values.Select(subscription => subscription.Worker).ToArray();
            if (_pending > 0)
            {
                ServerLog.Write(Name, "STOP", $"Незавершённых доставок в памяти: {_pending}");
                _idle.TrySetCanceled();
            }
        }
        _stop.Cancel();
        await Task.WhenAll(workers);
        _stop.Dispose();
    }

    private static TaskCompletionSource CompletedSource()
    {
        var source = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        source.SetResult();
        return source;
    }

    private sealed class Subscription(Subscriber subscriber)
    {
        public Subscriber Subscriber { get; } = subscriber;
        public HashSet<RentalEventType> EventTypes { get; } = new();
        public Channel<RentalEvent> Queue { get; } = Channel.CreateUnbounded<RentalEvent>(
            new UnboundedChannelOptions { SingleReader = true, AllowSynchronousContinuations = false });
        public Task Worker { get; set; } = Task.CompletedTask;
    }
}
