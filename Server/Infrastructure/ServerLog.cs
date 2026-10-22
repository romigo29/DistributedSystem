namespace CarRentalSystem.Server.Infrastructure;

public static class ServerLog
{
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
