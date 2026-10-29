using System.Text.Json;
using System.Text.Json.Serialization;

namespace CarRentalSystem.Shared.Models;

[JsonConverter(typeof(JsonStringEnumConverter<RentalEventType>))]
public enum RentalEventType
{
    RentalCreated,
    RentalCancelled,
    CarReturned
}

public sealed record RentalEvent(
	RentalEventType EventType,
	int EntityId,
	DateTimeOffset Timestamp,
	JsonElement Data)
{
	public Guid EventId { get; init; } = Guid.NewGuid();
	public string ClientId { get; init; } = "Unknown";
	public Guid RequestId { get; init; }

	public void Validate()
	{
		if (!Enum.IsDefined(EventType))
			throw new ArgumentException($"Неизвестный тип события: '{EventType}'.");
		if (EventId == Guid.Empty || EntityId <= 0 || Timestamp == default)
			throw new ArgumentException("Некорректные идентификаторы или время события.");
		if (Data.ValueKind != JsonValueKind.Object)
			throw new ArgumentException("Данные события должны быть JSON-объектом.");
	}
}
