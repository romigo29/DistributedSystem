using CarRentalSystem.Shared.Models;

namespace CarRentalSystem.Server.Infrastructure;

public sealed class Subscriber
{
    private readonly Func<RentalEvent, CancellationToken, Task> _handler;
    private readonly object _sync = new();
    private bool _available = true;
    private int _failuresRemaining;
    private TimeSpan _delay;

    public string Name { get; }

    public bool IsAvailable
    {
        get { lock (_sync) return _available; }
        set { lock (_sync) _available = value; }
    }

    public TimeSpan Delay
    {
        get { lock (_sync) return _delay; }
        set
        {
            if (value < TimeSpan.Zero || value.TotalMilliseconds > int.MaxValue)
                throw new ArgumentOutOfRangeException(nameof(value));
            lock (_sync) _delay = value;
        }
    }

    public Subscriber(string name, Func<RentalEvent, CancellationToken, Task> handler,
        TimeSpan delay = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(handler);
        Name = name;
        _handler = handler;
        Delay = delay;
    }

    public void FailNext(int attempts)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(attempts);
        lock (_sync) _failuresRemaining = attempts;
    }

    public async Task HandleAsync(RentalEvent rentalEvent, CancellationToken cancellationToken)
    {
        TimeSpan delay;
        lock (_sync)
        {
            EnsureAvailable($"Subscriber {Name} недоступен.");
            delay = _delay;
        }

        await Task.Delay(delay, cancellationToken);

        lock (_sync)
        {
            EnsureAvailable($"Subscriber {Name} отключился во время обработки.");
            if (_failuresRemaining > 0)
            {
                _failuresRemaining--;
                throw new IOException($"Искусственная ошибка соединения с {Name}.");
            }
        }

        await _handler(rentalEvent, cancellationToken);
    }

    private void EnsureAvailable(string message)
    {
        if (!_available)
            throw new IOException(message);
    }
}
