using CarRentalSystem.Server.Storage;

namespace CarRentalSystem.Server;

internal class Program
{
    private static async Task Main(string[] args)
    {

        var databasePath = Environment.GetEnvironmentVariable("CAR_RENTAL_DB_PATH");
        if (string.IsNullOrWhiteSpace(databasePath))
            databasePath = Path.Combine(AppContext.BaseDirectory, "data", "car-rental.db");
        var repository = new SqliteRentalRepository(databasePath);
        repository.Initialize();
        Console.WriteLine($"База данных SQLite: {repository.DatabasePath}");
        if (args.Contains("--init-db")) return;

        var businessLogic = new RentalBusinessLogic(repository, timeResponseDelay: TimeSpan.FromMilliseconds(500));
        var requestHandler = new RequestHandler(businessLogic);

        var server = new RentalServer(port: 5000, requestHandler);

		businessLogic.CarReserved += car =>
		{
			Console.WriteLine($"[СОБЫТИЕ] Автомобиль №{car.Id} зарезервирован");
		};

		businessLogic.RentalCreated += rental =>
		{
			Console.WriteLine($"[СОБЫТИЕ] Аренда №{rental.Id} создана");
		};

		businessLogic.RentalCancelled += rental =>
		{
			Console.WriteLine($"[СОБЫТИЕ] Аренда №{rental.Id} отменена");
		};

		businessLogic.CarReturned += rental =>
		{
			Console.WriteLine($"[СОБЫТИЕ] Автомобиль по аренде №{rental.Id} возвращён");
		};

		await server.StartAsync();
    }
}
