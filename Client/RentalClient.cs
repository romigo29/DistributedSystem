using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using CarRentalSystem.Shared.Protocol;

namespace CarRentalSystem.Client;

/// <summary>
/// Отвечает за сетевое взаимодействие с сервером: подключение,
/// отправку Request и получение Response по протоколу "одна JSON-строка на сообщение".
/// </summary>
public class RentalClient
{
    private readonly string _host;
    private readonly int _port;
    private TcpClient? _tcpClient;
    private StreamReader? _reader;
    private StreamWriter? _writer;

    public RentalClient(string host, int port)
    {
        _host = host;
        _port = port;
    }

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
            throw new InvalidOperationException("Клиент не подключен к серверу.");

        var json = JsonSerializer.Serialize(request);
        await _writer.WriteLineAsync(json);

        var responseLine = await _reader.ReadLineAsync()
            ?? throw new IOException("Сервер закрыл соединение без ответа.");

        return JsonSerializer.Deserialize<Response>(responseLine)
            ?? throw new IOException("Не удалось разобрать ответ сервера.");
    }

    public void Disconnect()
    {
        _reader?.Dispose();
        _writer?.Dispose();
        _tcpClient?.Close();
    }
}
