using CarRentalSystem.Server.Infrastructure;
using CarRentalSystem.Server.Storage;

namespace CarRentalSystem.Server;

internal class Program
{
	private static async Task Main()
	{
		using var primary = new PostgresRentalRepository(
			StorageConnectionStrings.Primary);
		using var replica = new PostgresRentalRepository(
			StorageConnectionStrings.Replica);

		var storage = new ReplicatedRentalStorage(primary, replica);

		if (!storage.Initialize())
			return;

		var businessLogic = new RentalBusinessLogic(
			storage,
			timeResponseDelay: TimeSpan.FromMilliseconds(500));
		var requestHandler = new RequestHandler(businessLogic);
		var server = new RentalServer(port: 5000, requestHandler);

		businessLogic.CarReserved += car =>
			ServerLog.Write($"[СОБЫТИЕ] Автомобиль №{car.Id} зарезервирован");

		businessLogic.RentalCreated += rental =>
			ServerLog.Write($"[СОБЫТИЕ] Аренда №{rental.Id} создана");

		businessLogic.RentalCancelled += rental =>
			ServerLog.Write($"[СОБЫТИЕ] Аренда №{rental.Id} отменена");

		businessLogic.CarReturned += rental =>
			ServerLog.Write(
				$"[СОБЫТИЕ] Автомобиль по аренде №{rental.Id} возвращён");

		try
		{
			await server.StartAsync();
		}
		catch (System.Net.Sockets.SocketException exception)
		{
			ServerLog.Write("Ошибка TCP-сервера", exception.Message);
		}
	}
}
