using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using CarRentalSystem.Shared.Protocol;

namespace CarRentalSystem.Client;

public class RentalClient
{
    private readonly string _host;
    private readonly int _port;
    private TcpClient? _tcpClient;
    private StreamReader? _reader;
    private StreamWriter? _writer;

    public RentalClient(string host, int port, string? customerId = null)
    {
        _host = host;
        _port = port;
        CustomerId = customerId?.Trim() ?? string.Empty;
        ClientId = string.IsNullOrWhiteSpace(CustomerId)
            ? $"Client {Environment.ProcessId}"
            : $"Client {CustomerId}";
    }

    public string CustomerId { get; }
    public string ClientId { get; }

    public async Task ConnectAsync()
    {
        _tcpClient = new TcpClient();
        await _tcpClient.ConnectAsync(_host, _port);

        var stream = _tcpClient.GetStream();
        _reader = new StreamReader(stream, Encoding.UTF8);
        _writer = new StreamWriter(stream, Encoding.UTF8) { AutoFlush = true };
    }

    public async Task<Response> SendAsync(Request request)
    {
        if (_writer is null || _reader is null)
            throw new InvalidOperationException("Клиент не подключен к серверу");

        request.ClientId = ClientId;
        var json = JsonSerializer.Serialize(request);
        await _writer.WriteLineAsync(json);

        var responseLine = await _reader.ReadLineAsync()
            ?? throw new IOException("Сервер закрыл соединение без ответа");

        return JsonSerializer.Deserialize<Response>(responseLine)
            ?? throw new IOException("Не удалось разобрать ответ сервера");
    }

    public void Disconnect()
    {
        _reader?.Dispose();
        _writer?.Dispose();
        _tcpClient?.Close();
    }
}
