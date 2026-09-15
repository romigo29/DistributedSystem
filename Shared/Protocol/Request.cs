using System.Text.Json;

namespace CarRentalSystem.Shared.Protocol;

public class Request
{
    public Guid RequestId { get; set; } = Guid.NewGuid();
    public string ClientId { get; set; } = string.Empty;
    public OperationType Operation { get; set; }
    public JsonElement Payload { get; set; }
}
