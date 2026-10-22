namespace CarRentalSystem.Server.Storage;

public enum StorageState
{
	Available,
	Unavailable
}


public static class StorageConnectionStrings
{
	private const string PrimaryDefault =
		"Host=127.0.0.1;Port=5432;Database=car_rental;" +
		"Username=rental;Password=rental_local_password;" +
		"Timeout=2;Command Timeout=5;Pooling=false";

	private const string ReplicaDefault =
		"Host=127.0.0.1;Port=5433;Database=car_rental;" +
		"Username=rental;Password=rental_local_password;" +
		"Timeout=2;Command Timeout=5;Pooling=false";

	public static string Primary =>
		Environment.GetEnvironmentVariable("PRIMARY_CONNECTION_STRING")
		?? PrimaryDefault;

	public static string Replica =>
		Environment.GetEnvironmentVariable("REPLICA_CONNECTION_STRING")
		?? ReplicaDefault;
}


