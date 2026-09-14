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
            Console.WriteLine("Клиент подключился");
            _ = HandleClientAsync(tcpClient);
        }
    }

    private async Task HandleClientAsync(TcpClient tcpClient)
    {
        using (tcpClient)
        {
            var stream = tcpClient.GetStream();
            using var reader = new StreamReader(stream, Encoding.UTF8);
            using var writer = new StreamWriter(stream, Encoding.UTF8) { AutoFlush = true };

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

                var response = _requestHandler.Handle(line);
                var responseJson = JsonSerializer.Serialize(response);
                await writer.WriteLineAsync(responseJson);
            }

            Console.WriteLine("Клиент отключился");
        }
    }
}
