namespace CarRentalSystem.Client;

/// <summary>
/// Точка входа клиента. Отвечает за пользовательский интерфейс (меню)
/// и связывает ввод пользователя -> RequestBuilder -> Client -> вывод ответа.
/// </summary>
internal class Program
{
    private static async Task Main(string[] args)
    {
        Console.WriteLine("=== Car Rental System — Клиент ===");

        var client = new RentalClient(host: "127.0.0.1", port: 5000);

        try
        {
            await client.ConnectAsync();
            Console.WriteLine("Подключение к серверу установлено.\n");
        }
        catch (Exception ex)
        {
            // Требование 8: сервер недоступен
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
                    case "0":
                        running = false;
                        break;
                    default:
                        Console.WriteLine("Неизвестный пункт меню, попробуйте снова.");
                        break;
                }
            }
            catch (Exception ex)
            {
                // Требование 8: ошибка сетевого взаимодействия во время запроса
                Console.WriteLine($"Ошибка при обращении к серверу: {ex.Message}");
            }

            Console.WriteLine();
        }

        client.Disconnect();
    }

    private static void PrintMenu()
    {
        Console.WriteLine("Выберите операцию:");
        Console.WriteLine("  1 - Поиск автомобилей (SearchCar)");
        Console.WriteLine("  2 - Оформить аренду (CreateRental)");
        Console.WriteLine("  3 - Отменить аренду (CancelRental)");
        Console.WriteLine("  4 - Вернуть автомобиль (ReturnCar)");
        Console.WriteLine("  0 - Выход");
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

        Console.Write("Id клиента (CustomerId): ");
        var customerId = Console.ReadLine() ?? string.Empty;

        Console.Write("Дата начала аренды (yyyy-MM-dd): ");
        var startDate = Console.ReadLine() ?? string.Empty;

        Console.Write("Дата окончания аренды (yyyy-MM-dd): ");
        var endDate = Console.ReadLine() ?? string.Empty;

        var request = RequestBuilder.BuildCreateRentalRequest(carId, customerId, startDate, endDate);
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
}
