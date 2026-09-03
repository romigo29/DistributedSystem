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

        await server.StartAsync();
    }
}
