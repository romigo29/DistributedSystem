using System.Text.Json;

namespace CarRentalSystem.Shared.Protocol;

/// <summary>
/// Единый формат запроса клиент -> сервер.
/// Payload хранит параметры конкретной операции в виде JSON-элемента,
/// чтобы не создавать отдельный тип сообщения на каждую операцию.
/// </summary>
public class Request
{
    public Guid RequestId { get; set; } = Guid.NewGuid();
    public OperationType Operation { get; set; }
    public JsonElement Payload { get; set; }
}
