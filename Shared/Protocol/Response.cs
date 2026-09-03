using System.Text.Json;

namespace CarRentalSystem.Shared.Protocol;

public enum ErrorCode
{
    None,
    UnknownOperation,
    ObjectNotFound,
    InvalidInput,
    InternalError
}

/// <summary>
/// Единый формат ответа сервер -> клиент.
/// </summary>
public class Response
{
    public Guid RequestId { get; set; }
    public bool Success { get; set; }
    public ErrorCode Error { get; set; } = ErrorCode.None;
    public string? ErrorMessage { get; set; }
    public JsonElement? Data { get; set; }
}
