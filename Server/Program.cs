using CarRentalSystem.Server.Storage;
using System.Text.Json;

namespace CarRentalSystem.Server;

internal class Program
{
	private static async Task Main()
	{

		var connectionString = PostgresRentalRepository.DefaultConnectionString;
		var replicaConnectionString = PostgresRentalRepository.replicaConnectionString;

		using var primary = new PostgresRentalRepository(connectionString);
		using var replica = new PostgresRentalRepository(replicaConnectionString);

		var primaryAvailable = CheckStorage("Primary", primary);
		var replicaAvailable = CheckStorage("Replica", replica);

		if (!primaryAvailable || !replicaAvailable)
		{
			Console.WriteLine("Запуск невозможен: один из экземпляров недоступен.");
			return;
		}

		if (!HaveSameData(primary, replica))
		{
			Console.WriteLine("Начальное состояние: Primary != Replica");
			return;
		}

		Console.WriteLine("Начальное состояние: Primary = Replica");
		Console.WriteLine("Подключение к PostgreSQL установлено");

		var businessLogic = new RentalBusinessLogic(primary, timeResponseDelay: TimeSpan.FromMilliseconds(500), replica: replica);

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

	private static bool CheckStorage(string name, PostgresRentalRepository repository)
	{
		try
		{
			repository.CheckConnection();
			Console.WriteLine(
				$"[{DateTime.Now:HH:mm:ss.fff}] {name} -> AVAILABLE");

			return true;
		}
		catch (Exception ex)
		{
			Console.WriteLine(
				$"[{DateTime.Now:HH:mm:ss.fff}] {name} -> UNAVAILABLE: {ex.Message}");

			return false;
		}
	}

	private static bool HaveSameData(PostgresRentalRepository primary, PostgresRentalRepository replica)
	{
		return CreateSnapshot(primary) == CreateSnapshot(replica);
	}

	private static string CreateSnapshot(PostgresRentalRepository repository)
	{
		return JsonSerializer.Serialize(repository.Read(db => new
		{
			Cars = db.SearchCars(null),
			Rentals = db.GetRentals(),
			Payments = db.GetPayments()
		}));
	}
}
