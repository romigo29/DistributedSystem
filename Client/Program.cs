namespace CarRentalSystem.Client;

internal class Program
{
    private static async Task Main(string[] args)
    {
        Console.Write("Id клиента (CustomerId): ");
        var customerId = Console.ReadLine();

		var clockOffset = customerId?.Trim() switch
		{
			"1" => TimeSpan.FromSeconds(7),
			"2" => TimeSpan.FromSeconds(-5),
			_ => TimeSpan.Zero
		};

		var client = new RentalClient(
			host: "127.0.0.1",
			port: 5000,
			customerId,
			clockOffset);


        try
        {
            await client.ConnectAsync();
            Console.WriteLine($"{client.ClientId}: подключение к серверу установлено\n");
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Не удалось подключиться к серверу: {ex.Message}");
            return;
        }

        var running = true;
        while (running)
        {
            PrintMenu();
            var choice = Console.ReadLine();

            try
            {
                switch (choice)
                {
                    case "1":
                        await HandleSearchCar(client);
                        break;
                    case "2":
                        await HandleCreateRental(client);
                        break;
                    case "3":
                        await HandleCancelRental(client);
                        break;
                    case "4":
                        await HandleReturnCar(client);
                        break;
					case "5":
						ShowClientTime(client);
						break;

					case "6":
						await SynchronizeTime(client);
						break;
					case "0":
                        running = false;
                        break;
                    default:
                        Console.WriteLine("Неизвестный пункт меню, попробуйте снова");
                        break;
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Ошибка при обращении к серверу: {ex.Message}");
            }

            Console.WriteLine();
        }

        client.Disconnect();
    }

    private static void PrintMenu()
    {
        Console.WriteLine("Выберите операцию:");
        Console.WriteLine("1 - Поиск автомобилей");
        Console.WriteLine("2 - Оформить аренду");
        Console.WriteLine("3 - Отменить аренду");
        Console.WriteLine("4 - Вернуть автомобиль");
		Console.WriteLine("5 - Показать локальное время");
		Console.WriteLine("6 - Синхронизировать время с сервером");
		Console.WriteLine("0 - Выход");
        Console.Write("> ");
    }

    private static async Task HandleSearchCar(RentalClient client)
    {
        Console.Write("Город (Enter — без фильтра): ");
        var city = Console.ReadLine();

        var request = RequestBuilder.BuildSearchCarRequest(city);
        var response = await client.SendAsync(request);

        ResponsePrinter.Print(response);
    }

    private static async Task HandleCreateRental(RentalClient client)
    {
        Console.Write("Id автомобиля (CarId): ");
        var carId = Console.ReadLine() ?? string.Empty;

        Console.Write("Дата начала аренды (dd.MM.yyyy): ");
        var startDate = Console.ReadLine() ?? string.Empty;

        Console.Write("Дата окончания аренды (dd.MM.yyyy): ");
        var endDate = Console.ReadLine() ?? string.Empty;

        var request = RequestBuilder.BuildCreateRentalRequest(
            carId, client.CustomerId, startDate, endDate);
        var response = await client.SendAsync(request);

        ResponsePrinter.Print(response);
    }

    private static async Task HandleCancelRental(RentalClient client)
    {
        Console.Write("Id аренды (RentalId): ");
        var rentalId = Console.ReadLine() ?? string.Empty;

        var request = RequestBuilder.BuildCancelRentalRequest(rentalId);
        var response = await client.SendAsync(request);

        ResponsePrinter.Print(response);
    }

    private static async Task HandleReturnCar(RentalClient client)
    {
        Console.Write("Id аренды (RentalId): ");
        var rentalId = Console.ReadLine() ?? string.Empty;

        var request = RequestBuilder.BuildReturnCarRequest(rentalId);
        var response = await client.SendAsync(request);

        ResponsePrinter.Print(response);
    }

	private static void ShowClientTime(RentalClient client)
	{
		Console.WriteLine(
			$"Локальное время: {client.LocalTimeUtc:HH:mm:ss.fff} UTC");

		Console.WriteLine(
			$"Клиентская погрешность: {client.ClockOffset.TotalSeconds:+0.###;-0.###;0} секунд");


		if (client.ClockCorrection == TimeSpan.Zero)
		{
			Console.WriteLine("Клиентское время не синхронизировано с сервером");
		}
		else
		{
			Console.WriteLine(
				$"Скорректированное время: {client.CorrectedTimeUtc:HH:mm:ss.fff} UTC");
		}
	}

	private static async Task SynchronizeTime(RentalClient client)
	{
		var result = await client.SynchronizeTimeAsync();

		Console.WriteLine(
			$"Время запроса: {result.RequestLocalTime:HH:mm:ss.fff} UTC");

		Console.WriteLine(
			$"Время ответа: {result.ResponseLocalTime:HH:mm:ss.fff} UTC");

		Console.WriteLine(
			$"Время сервера: {result.ServerTimeUtc:HH:mm:ss.fff} UTC");

		Console.WriteLine(
			$"RTT: {result.RoundTripTime.TotalMilliseconds:F0} ms");

		Console.WriteLine(
			$"Предполагаемая сетевая задержка: " +
			$"{result.EstimatedNetworkDelay.TotalMilliseconds:F0} ms");

		Console.WriteLine(
			$"Рассчитанная погрешность: " +
			$"{result.CalculatedOffset.TotalSeconds:+0.000;-0.000;0.000} seconds");

		Console.WriteLine(
			$"Скорректированное время: {result.CorrectedTimeUtc:HH:mm:ss.fff} UTC");
	}
}
