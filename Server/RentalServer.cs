using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using CarRentalSystem.Shared.Protocol;

namespace CarRentalSystem.Server;

public class RentalServer
{
    private readonly int _port;
    private readonly RequestHandler _requestHandler;
    private int _lastConnectionId;

    public RentalServer(int port, RequestHandler requestHandler)
    {
        _port = port;
        _requestHandler = requestHandler;
    }

    public async Task StartAsync()
    {
        var listener = new TcpListener(IPAddress.Any, _port);
        listener.Start();
        Console.WriteLine($"Сервер запущен, ожидание подключений на порту {_port}...");

        while (true)
        {
            var tcpClient = await listener.AcceptTcpClientAsync();
            var connectionId = Interlocked.Increment(ref _lastConnectionId);
            _ = Task.Run(() => HandleClientAsync(tcpClient, connectionId));
        }
    }

    private async Task HandleClientAsync(TcpClient tcpClient, int connectionId)
    {
        using (tcpClient)
        {
            var stream = tcpClient.GetStream();
            using var reader = new StreamReader(stream, Encoding.UTF8);
            using var writer = new StreamWriter(stream, Encoding.UTF8) { AutoFlush = true };
            var connectionClientId = $"Client {connectionId}";
            var clientIdentified = false;

            while (true)
            {
                string? line;
                try
                {
                    line = await reader.ReadLineAsync();
                }
                catch (IOException)
                {
                    break;
                }

                if (line is null)
                    break;

                var (clientId, operation) = DescribeRequest(line, connectionId);
                if (!clientIdentified)
                {
                    connectionClientId = clientId;
                    clientIdentified = true;
                    Console.WriteLine($"{connectionClientId}: подключился");
                }

                LogRequest(clientId, operation, "START");
                Response response;
                try
                {
                    response = await _requestHandler.HandleAsync(line);
                }
                finally
                {
                    LogRequest(clientId, operation, "END");
                }

                var responseJson = JsonSerializer.Serialize(response);
                try
                {
                    await writer.WriteLineAsync(responseJson);
                }
                catch (IOException)
                {
                    break;
                }
            }

            Console.WriteLine($"{connectionClientId}: отключился");
        }
    }

    private static (string ClientId, string Operation) DescribeRequest(string rawJson, int connectionId)
    {
        try
        {
            var request = JsonSerializer.Deserialize<Request>(rawJson);
            if (request is null)
                return ($"Client {connectionId}", "Некорректный запрос");

            var clientId = string.IsNullOrWhiteSpace(request.ClientId)
                ? $"Client {connectionId}"
                : request.ClientId;
            return (clientId, request.Operation.ToString());
        }
        catch (JsonException)
        {
            return ($"Client {connectionId}", "Некорректный запрос");
        }
    }

    private static void LogRequest(string clientId, string operation, string phase)
    {
        Console.WriteLine(
            $"[{DateTime.Now:HH:mm:ss.fff}] {clientId} -> {phase}; " +
            $"операция: {operation}; поток: {Environment.CurrentManagedThreadId}");
    }
}
