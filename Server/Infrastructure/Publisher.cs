using System.Diagnostics;
using CarRentalSystem.Shared.Models;

namespace CarRentalSystem.Server.Infrastructure;

public sealed class Publisher
{
    private readonly IEventBroker[] _brokers;

    public Publisher(params IEventBroker[] brokers)
    {
        ArgumentNullException.ThrowIfNull(brokers);
        if (brokers.Length == 0 || brokers.Any(broker => broker is null))
            throw new ArgumentException("Нужен хотя бы один Broker.", nameof(brokers));
        _brokers = brokers.ToArray();
    }

    public PublicationResult Publish(RentalEvent rentalEvent)
    {
        var started = Stopwatch.GetTimestamp();
        try
        {
            ArgumentNullException.ThrowIfNull(rentalEvent);
            Enum.IsDefined(rentalEvent.EventType);

		}
        catch (Exception exception) when (exception is ArgumentException or ObjectDisposedException)
        {
            ServerLog.Write("Publisher", "REJECTED", exception.Message);
            return new PublicationResult(false, null, exception.Message);
        }

        ServerLog.Event("Publisher", "PUBLISH", rentalEvent);
        var errors = new List<string>();

        foreach (var broker in _brokers)
        {
            try
            {
                var result = broker.Publish(rentalEvent);
                if (result.Success)
                {
                    ServerLog.Event("Publisher", "ACCEPTED", rentalEvent,
                        $"Broker={broker.Name}; PublicationMs={Stopwatch.GetElapsedTime(started).TotalMilliseconds:F1}");
                    return result;
                }
                errors.Add($"{broker.Name}: {result.Message}");
               
            }
            catch (Exception exception)
            {
                errors.Add($"{broker.Name}: {exception.Message}");
         
            }
        }

        var message = string.Join(" | ", errors);
        ServerLog.Event("Publisher", "FAIL", rentalEvent, message);
        return new PublicationResult(false, null, message);
    }
}
