namespace CarRentalSystem.Server.Storage;

public interface IRentalRepository
{
	StorageState GetState();

	T Read<T>(Func<RentalDataSession, T> operation);

	T Write<T>(Func<RentalDataSession, T> operation);
}
