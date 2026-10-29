using System.Diagnostics;
using System.Threading.Channels;
using CarRentalSystem.Shared.Models;

namespace CarRentalSystem.Server.Infrastructure;

// Publisher зависит только от приёма события, а не от управления подписками.
public interface IEventBroker
{
	string Name { get; }
	PublicationResult Publish(RentalEvent rentalEvent);
}

// Success означает принятие в очередь. Обработка завершается независимо.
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

    // Включает ожидающие, обрабатываемые и повторяемые доставки.
    public int PendingCount { get { lock (_sync) return _pending; } }

    public Broker(string name = "Broker1", TimeSpan? retryDelay = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        Name = name;
        _retryDelay = retryDelay ?? TimeSpan.FromSeconds(1);
        if (_retryDelay <= TimeSpan.Zero || _retryDelay.TotalMilliseconds > int.MaxValue)
            throw new ArgumentOutOfRangeException(nameof(retryDelay));
    }

    public void Register(Subscriber subscriber)
    {
        ArgumentNullException.ThrowIfNull(subscriber);
        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_subscribers.TryGetValue(subscriber.Name, out var existing))
            {
                if (!ReferenceEquals(existing.Subscriber, subscriber))
                    throw new ArgumentException($"Имя {subscriber.Name} уже зарегистрировано.");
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
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (!_subscribers.TryGetValue(subscriberName, out var subscription))
                throw new ArgumentException($"Subscriber '{subscriberName}' не зарегистрирован.");
            subscription.EventTypes.Add(eventType);
        }
        ServerLog.Write(Name, "SUBSCRIBE", $"{subscriberName}; {eventType}");
    }

    public PublicationResult Publish(RentalEvent rentalEvent)
    {
        ArgumentNullException.ThrowIfNull(rentalEvent);
        rentalEvent.Validate();

        lock (_sync)
        {
            if (_disposed || !_available)
                return new PublicationResult(false, Name, "Broker недоступен.");

            var recipients = _subscribers.Values
                .Where(subscription => subscription.EventTypes.Contains(rentalEvent.EventType))
                .ToArray();

            if (recipients.Length == 0)
            {
                ServerLog.Event(Name, "NO_SUBSCRIBERS", rentalEvent);
                return new PublicationResult(false, Name, "Нет подписчиков на этот тип события.");
            }

            // Очередь владеет снимком JSON, а не временем жизни JsonDocument вызывающего кода.
            var snapshot = rentalEvent with { Data = rentalEvent.Data.Clone() };
            var dispatch = new Dispatch(snapshot, recipients.Length);
            if (_pending == 0)
                _idle = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _pending += recipients.Length;

            ServerLog.Event(Name, "EVENT_RECEIVED", snapshot, $"Recipients={recipients.Length}");
            foreach (var recipient in recipients)
                recipient.Queue.Writer.TryWrite(dispatch);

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
            await foreach (var dispatch in subscription.Queue.Reader.ReadAllAsync(cancellationToken))
            {
                await DeliverAsync(subscription.Subscriber, dispatch, cancellationToken);

                if (Interlocked.Decrement(ref dispatch.Remaining) == 0)
                    ServerLog.Event(Name, "EVENT_COMPLETED", dispatch.Event,
                        $"AllSubscribersMs={Stopwatch.GetElapsedTime(dispatch.Started).TotalMilliseconds:F1}");

                lock (_sync)
                {
                    _pending--;
                    if (_pending == 0)
                        _idle.TrySetResult();
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Остановка процесса прекращает фоновые обработчики.
        }
    }

    private async Task DeliverAsync(Subscriber subscriber, Dispatch dispatch,
        CancellationToken cancellationToken)
    {
        var attempt = 0;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!IsAvailable)
            {
                await Task.Delay(_retryDelay, cancellationToken);
                continue;
            }

            attempt++;
            var started = Stopwatch.GetTimestamp();
            ServerLog.Event(Name, "DELIVER", dispatch.Event,
                $"Subscriber={subscriber.Name}; Attempt={attempt}; " +
                $"DeliveryMs={Stopwatch.GetElapsedTime(dispatch.Started).TotalMilliseconds:F1}");

            try
            {
                ServerLog.Event(subscriber.Name, "START", dispatch.Event, $"Attempt={attempt}");
                await subscriber.HandleAsync(dispatch.Event, cancellationToken);
                ServerLog.Event(subscriber.Name, "SUCCESS", dispatch.Event,
                    $"Attempt={attempt}; ProcessingMs={Stopwatch.GetElapsedTime(started).TotalMilliseconds:F1}");
                return;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception)
            {
                ServerLog.Event(Name, "DELIVERY_FAILED", dispatch.Event,
                    $"Subscriber={subscriber.Name}; Attempt={attempt}; " +
                    $"ProcessingMs={Stopwatch.GetElapsedTime(started).TotalMilliseconds:F1}; {exception.Message}");
                ServerLog.Event(Name, "RETRY_SCHEDULED", dispatch.Event,
                    $"Subscriber={subscriber.Name}; DelayMs={_retryDelay.TotalMilliseconds:F0}");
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
        public Channel<Dispatch> Queue { get; } = Channel.CreateUnbounded<Dispatch>(
            new UnboundedChannelOptions { SingleReader = true, AllowSynchronousContinuations = false });
        public Task Worker { get; set; } = Task.CompletedTask;
    }

    // Общий счётчик нужен только для измерения завершения всех получателей события.
    private sealed class Dispatch(RentalEvent rentalEvent, int remaining)
    {
        public RentalEvent Event { get; } = rentalEvent;
        public long Started { get; } = Stopwatch.GetTimestamp();
        public int Remaining = remaining;
    }
}
