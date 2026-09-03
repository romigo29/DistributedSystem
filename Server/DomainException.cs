using CarRentalSystem.Shared.Protocol;

namespace CarRentalSystem.Server;

/// <summary>
/// Ожидаемая ошибка бизнес-логики (объект не найден, некорректные входные данные и т.п.),
/// которую RequestHandler превращает в корректный Response вместо падения сервера.
/// </summary>
public class DomainException : Exception
{
    public ErrorCode Error { get; }

    public DomainException(ErrorCode error, string message) : base(message)
    {
        Error = error;
    }
}
