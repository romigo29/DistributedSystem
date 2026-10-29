using CarRentalSystem.Shared.Models;

namespace CarRentalSystem.Server.Infrastructure;

public static class ServerLog
{
	public static void Event(string source, string action, RentalEvent rentalEvent, string? details = null)
	{
		Write(source, action,
			$"Client={rentalEvent.ClientId}; {rentalEvent.EventType}; " +
			$"EntityId={rentalEvent.EntityId}; EventId={rentalEvent.EventId}; " +
			$"RequestId={rentalEvent.RequestId}" +
			(string.IsNullOrEmpty(details) ? string.Empty : $"; {details}"));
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
