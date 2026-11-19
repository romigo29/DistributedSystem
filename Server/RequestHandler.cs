using System.Text.Json;
using CarRentalSystem.Shared.Protocol;

namespace CarRentalSystem.Server;

public class RequestHandler
{
    private readonly RentalBusinessLogic _businessLogic;

    public event Action<Request>? CreateRentalProcessingStarted
    {
        add => _businessLogic.CreateRentalProcessingStarted += value;
        remove => _businessLogic.CreateRentalProcessingStarted -= value;
    }

    public RequestHandler(RentalBusinessLogic businessLogic)
    {
        _businessLogic = businessLogic;
    }

    public Response Handle(string rawJson)
        => HandleAsync(rawJson).GetAwaiter().GetResult();

    public async Task<Response> HandleAsync(string rawJson)
    {
        Request? request;
        try
        {
            request = JsonSerializer.Deserialize<Request>(rawJson);
        }
        catch (JsonException)
        {
            return new Response
            {
                Success = false,
                Error = ErrorCode.InvalidInput,
                ErrorMessage = "Некорректный формат запроса (ожидался JSON)"
            };
        }

        if (request is null)
        {
            return new Response
            {
                Success = false,
                Error = ErrorCode.InvalidInput,
                ErrorMessage = "Пустой запрос"
            };
        }

        try
        {
            switch (request.Operation)
            {
                case OperationType.Connect:
                    return new Response
                    {
                        RequestId = request.RequestId,
                        Success = true
                    };
                case OperationType.SearchCar:
                    return _businessLogic.SearchCar(request);
                case OperationType.CreateRental:
                    return await _businessLogic.CreateRentalAsync(request);
                case OperationType.CancelRental:
                    return await _businessLogic.CancelRentalAsync(request);
                case OperationType.ReturnCar:
                    return await _businessLogic.ReturnCarAsync(request);
				case OperationType.TimeRequest:
					return await _businessLogic.GetServerTimeAsync(request);
				default:
                    return new Response
                    {
                        RequestId = request.RequestId,
                        Success = false,
                        Error = ErrorCode.UnknownOperation,
                        ErrorMessage = $"Операция '{request.Operation}' не поддерживается"
                    };
            }
        }
        catch (DomainException ex)
        {
            return new Response
            {
                RequestId = request.RequestId,
                Success = false,
                Error = ex.Error,
                ErrorMessage = ex.Message
            };
        }
        catch (Exception ex)
        {
            return new Response
            {
                RequestId = request.RequestId,
                Success = false,
                Error = ErrorCode.InternalError,
                ErrorMessage = $"Внутренняя ошибка сервера: {ex.Message}"
            };
        }
    }
}
