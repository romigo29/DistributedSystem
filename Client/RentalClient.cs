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
	private readonly TimeSpan _clockOffset;
	private TimeSpan _clockCorrection = TimeSpan.Zero;

	public RentalClient(
	string host,
	int port,
	string? customerId = null,
	TimeSpan? clockOffset = null)
	{
		_host = host;
		_port = port;
		_clockOffset = clockOffset ?? TimeSpan.Zero;

		CustomerId = customerId?.Trim() ?? string.Empty;
		ClientId = CustomerId;
	}

	public string CustomerId { get; }
    public string ClientId { get; }

	public TimeSpan ClockOffset => _clockOffset;
	public TimeSpan ClockCorrection => _clockCorrection;

	public DateTime LocalTimeUtc =>
		DateTime.UtcNow + _clockOffset;

	public DateTime CorrectedTimeUtc =>
		DateTime.UtcNow + _clockOffset + _clockCorrection;

	public async Task ConnectAsync()
    {
        _tcpClient = new TcpClient();
        await _tcpClient.ConnectAsync(_host, _port);

        var stream = _tcpClient.GetStream();
        _reader = new StreamReader(stream, Encoding.UTF8);
        _writer = new StreamWriter(stream, Encoding.UTF8) { AutoFlush = true };

        var response = await SendAsync(RequestBuilder.BuildConnectRequest());
        if (!response.Success)
            throw new IOException(response.ErrorMessage ?? "Сервер отклонил подключение");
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

	public async Task<TimeSynchronizationResult> SynchronizeTimeAsync()
	{
		var requestTimeUtc = DateTime.UtcNow;
		var requestLocalTime = requestTimeUtc + _clockOffset;

		var response = await SendAsync(RequestBuilder.BuildTimeRequest());

		var responseTimeUtc = DateTime.UtcNow;
		var responseLocalTime = responseTimeUtc + _clockOffset;

		if (!response.Success)
		{
			throw new InvalidOperationException(
				response.ErrorMessage ?? "Сервер не вернул время");
		}

		if (response.Data is not { } data)
		{
			throw new InvalidOperationException(
				"В ответе сервера отсутствует время");
		}

		var timeResponse = data.Deserialize<TimeResponsePayload>()
			?? throw new InvalidOperationException(
				"Не удалось прочитать время сервера");

		var rtt = responseTimeUtc - requestTimeUtc;
		var estimatedNetworkDelay = TimeSpan.FromTicks(rtt.Ticks / 2);

		var estimatedServerTimeAtResponse =
			timeResponse.ServerTimeUtc + estimatedNetworkDelay;

		_clockCorrection =
			estimatedServerTimeAtResponse - responseLocalTime;

		var correctedTime =
			responseLocalTime + _clockCorrection;

		return new TimeSynchronizationResult(
			RequestLocalTime: requestLocalTime,
			ResponseLocalTime: responseLocalTime,
			ServerTimeUtc: timeResponse.ServerTimeUtc,
			RoundTripTime: rtt,
			EstimatedNetworkDelay: estimatedNetworkDelay,
			CalculatedOffset: _clockCorrection,
			CorrectedTimeUtc: correctedTime);
	}

	public void Disconnect()
    {
        _reader?.Dispose();
        _writer?.Dispose();
        _tcpClient?.Close();
    }
}

public sealed record TimeSynchronizationResult(
	DateTime RequestLocalTime,
	DateTime ResponseLocalTime,
	DateTime ServerTimeUtc,
	TimeSpan RoundTripTime,
	TimeSpan EstimatedNetworkDelay,
	TimeSpan CalculatedOffset,
	DateTime CorrectedTimeUtc);
