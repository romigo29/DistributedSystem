using CarRentalSystem.Shared.Models;

namespace CarRentalSystem.Server.Infrastructure;

public sealed class Publisher
{
    private readonly IEventBroker[] _brokers;

    public Publisher(params IEventBroker[] brokers)
    {
        ArgumentNullException.ThrowIfNull(brokers);
        if (brokers.Length == 0 || brokers.Any(broker => broker is null))
            throw new ArgumentException("Нужен хотя бы один Broker", nameof(brokers));
        _brokers = brokers.ToArray();
    }

    public PublicationResult Publish(RentalEvent rentalEvent)
    {
        if (rentalEvent is null)
        {
            var error = new ArgumentNullException(nameof(rentalEvent)).Message;
            ServerLog.Write("Publisher", "REJECTED", error);
            return new PublicationResult(false, null, error);
        }

        var errors = new List<string>();

        foreach (var broker in _brokers)
        {
            try
            {
                var result = broker.Publish(rentalEvent);
                if (result.Success)
                {
                    ServerLog.Event(rentalEvent, broker.Name, null, "ACCEPTED");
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
        ServerLog.Event(rentalEvent, string.Join(',', _brokers.Select(broker => broker.Name)),
            null, "FAILED", message);
        return new PublicationResult(false, null, message);
    }
}
