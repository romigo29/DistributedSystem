using System.Net.Sockets;
using CarRentalSystem.Server.Cluster;
using CarRentalSystem.Server.Infrastructure;
using CarRentalSystem.Server.Storage;

namespace CarRentalSystem.Server;

internal class Program
{
    private static async Task Main()
    {
        var appMode = Environment.GetEnvironmentVariable("APP_MODE") ?? "default";
        ServerLog.Write($"APP_MODE={appMode} SERVICE=car-rental-server");

        using var primary = new PostgresRentalRepository(StorageConnectionStrings.Primary);
        using var replica = new PostgresRentalRepository(StorageConnectionStrings.Replica);
        var storage = new ReplicatedRentalStorage(primary, replica);
        if (!storage.Initialize()) return;

        using var stop = new CancellationTokenSource();
        ConsoleCancelEventHandler onCancel = (_, args) =>
        {
            args.Cancel = true;
            stop.Cancel();
        };
        Console.CancelKeyPress += onCancel;

        await using var cluster = new ClusterManager();
        await cluster.StartAsync(stop.Token);
        await using var demo = new PubSubDemo(cluster);

        var businessLogic = new RentalBusinessLogic(storage,
            timeResponseDelay: TimeSpan.FromMilliseconds(500),
            consensus: cluster.Consensus);
        businessLogic.EventOccurred += rentalEvent => demo.Publisher.Publish(rentalEvent);

        var server = new RentalServer(5000, new RequestHandler(businessLogic));
        Task serverTask = Task.CompletedTask;
        Task consoleTask = Task.CompletedTask;
        try
        {
            serverTask = server.StartAsync(stop.Token);
            consoleTask = demo.RunConsoleAsync(stop.Token);
            await Task.WhenAny(serverTask, consoleTask);
        }
        finally
        {
            stop.Cancel();
            try
            {
                await Task.WhenAll(serverTask, consoleTask);
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested)
            {
            }
            catch (SocketException exception)
            {
                ServerLog.Write("Ошибка TCP-сервера", exception.Message);
            }
            Console.CancelKeyPress -= onCancel;
        }
    }
}
