using CarRentalSystem.Server.Storage;

namespace CarRentalSystem.Server;

internal class Program
{
    private static async Task Main(string[] args)
    {
        Console.WriteLine("=== Car Rental System — Сервер ===");

        var repository = new InMemoryRepository();
        repository.SeedTestData();

        var businessLogic = new RentalBusinessLogic(repository);
        var requestHandler = new RequestHandler(businessLogic);

        var server = new RentalServer(port: 5000, requestHandler);

		businessLogic.CarReserved += car =>
		{
			Console.WriteLine($"[СОБЫТИЕ] Автомобиль #{car.Id} зарезервирован");
		};

		businessLogic.RentalCreated += rental =>
		{
			Console.WriteLine($"[СОБЫТИЕ] Аренда #{rental.Id} создана");
		};

		businessLogic.RentalCancelled += rental =>
		{
			Console.WriteLine($"[СОБЫТИЕ] Аренда #{rental.Id} отменена");
		};

		businessLogic.CarReturned += rental =>
		{
			Console.WriteLine($"[СОБЫТИЕ] Автомобиль по аренде #{rental.Id} возвращён");
		};

		await server.StartAsync();
    }
}
