using CarRentalSystem.Shared.Models;

namespace CarRentalSystem.Server.Infrastructure;

public static class ServerLog
{
	public static void Event(RentalEvent rentalEvent, string broker, string? subscriber,
		string result, string? error = null)
	{
		ArgumentNullException.ThrowIfNull(rentalEvent);
		var errorDetails = string.IsNullOrWhiteSpace(error) ? string.Empty : $"; Error={error}";

		Write($"Client={rentalEvent.ClientId}; Event={rentalEvent.EventType}; " +
			$"Publisher=Publisher; Broker={broker}; Subscriber={subscriber ?? "-"}; " +
			$"Result={result}{errorDetails}");
	}

	public static void Write(string message)
	{
		Console.WriteLine($"[{DateTime.Now:HH:mm:ss.fff}] {message}");
	}

	public static void Write(string source, string action, string? details = null)
	{
		var suffix = string.IsNullOrWhiteSpace(details)
			? string.Empty
			: $": {details}";

		Write($"{source} -> {action}{suffix}");
	}
}
