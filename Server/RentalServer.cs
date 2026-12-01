using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using CarRentalSystem.Server.Infrastructure;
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

    public async Task StartAsync(CancellationToken cancellationToken = default)
    {
        var listener = new TcpListener(IPAddress.Any, _port);
        listener.Start();
        ServerLog.Write(
            $"Сервер запущен, ожидание подключений на порту {_port}...");

        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                var tcpClient = await listener.AcceptTcpClientAsync(cancellationToken);
                _ = Task.Run(() => HandleClientAsync(tcpClient, cancellationToken));
            }
        }
        finally
        {
            listener.Stop();
        }
    }

    private async Task HandleClientAsync(TcpClient tcpClient, CancellationToken cancellationToken)
    {
        using (tcpClient)
        {
            var stream = tcpClient.GetStream();
            using var reader = new StreamReader(stream, Encoding.UTF8);
            using var writer = new StreamWriter(stream, Encoding.UTF8) { AutoFlush = true };
            var connectionClientId = "Неизвестный клиент";
            var clientIdentified = false;

            while (true)
            {
                string? line;
                try
                {
                    line = await reader.ReadLineAsync(cancellationToken);
                }
                catch (IOException)
                {
                    break;
                }
				catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
				{
					break;
				}

                if (line is null)
                    break;

                var (clientId, operation) = DescribeRequest(line);
                if (!clientIdentified)
                {
                    connectionClientId = clientId;
                    clientIdentified = true;
                    ServerLog.Write($"Клиент {clientId} подключился");
                }

                LogRequest(clientId, operation, "START");
                Response response;
                try
                {
                    response = await _requestHandler.HandleAsync(line);
					LogRequest(
	                    clientId,
	                    operation,
	                    response.Success
		                    ? "SUCCESS"
		                    : $"FAIL [{response.Error}]: {response.ErrorMessage}");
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

            if (clientIdentified)
                ServerLog.Write($"{connectionClientId}: отключился");
        }
    }

    private static (string ClientId, string Operation) DescribeRequest(string rawJson)
    {
        try
        {
            var request = JsonSerializer.Deserialize<Request>(rawJson);
            if (request is null)
                return ("Неизвестный клиент", "Некорректный запрос");

            var clientId = string.IsNullOrWhiteSpace(request.ClientId)
                ? "Неизвестный клиент"
                : request.ClientId;
			return (clientId, ToLogOperation(request.Operation));
		}
        catch (JsonException)
        {
            return ("Неизвестный клиент", "Некорректный запрос");
        }
    }

	private static void LogRequest(string clientId, string operation, string phase)
	{
		ServerLog.Write($"Клиент {clientId} -> {phase} {operation}");
	}

	private static string ToLogOperation(OperationType operation) =>
		operation switch
		{
			OperationType.Connect => "CONNECT",
			OperationType.CreateRental => "Reserve",
			OperationType.TimeRequest => "TIME_REQUEST",
			_ => operation.ToString()
		};
}
