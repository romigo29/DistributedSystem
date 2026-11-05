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

}
