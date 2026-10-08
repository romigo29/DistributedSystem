using CarRentalSystem.Server.Storage;

namespace CarRentalSystem.Server;

internal class Program
{
    private static async Task Main()
    {

        var connectionString = PostgresRentalRepository.DefaultConnectionString;
        using var repository = new PostgresRentalRepository(connectionString);
        try
        {
            repository.CheckConnection();
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Не удалось подключиться к PostgreSQL: {ex.Message}");
            return;
        }

        Console.WriteLine("Подключение к PostgreSQL установлено");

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

		try
		{
			await server.StartAsync();
		}
		catch (System.Net.Sockets.SocketException ex)
		{
			Console.WriteLine(
				$"Ошибка TCP-сервера: {ex.Message}");
		}
	}
}
