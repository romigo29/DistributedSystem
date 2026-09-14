using CarRentalSystem.Shared.Protocol;

namespace CarRentalSystem.Server;

public class DomainException : Exception
{
    public ErrorCode Error { get; }

    public DomainException(ErrorCode error, string message) : base(message)
    {
        Error = error;
    }
}
