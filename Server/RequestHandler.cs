using System.Text.Json;
using CarRentalSystem.Shared.Protocol;

namespace CarRentalSystem.Server;

/// <summary>
/// Принимает "сырую" строку от клиента, определяет операцию и
/// делегирует выполнение бизнес-логике. Отвечает за обработку
/// некорректных запросов (требование 8).
/// </summary>
public class RequestHandler
{
    private readonly RentalBusinessLogic _businessLogic;

    public RequestHandler(RentalBusinessLogic businessLogic)
    {
        _businessLogic = businessLogic;
    }

    public Response Handle(string rawJson)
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
                ErrorMessage = "Некорректный формат запроса (ожидался JSON)."
            };
        }

        if (request is null)
        {
            return new Response
            {
                Success = false,
                Error = ErrorCode.InvalidInput,
                ErrorMessage = "Пустой запрос."
            };
        }

        try
        {
            return request.Operation switch
            {
                OperationType.SearchCar => _businessLogic.SearchCar(request),
                OperationType.CreateRental => _businessLogic.CreateRental(request),
                OperationType.CancelRental => _businessLogic.CancelRental(request),
                OperationType.ReturnCar => _businessLogic.ReturnCar(request),
                _ => new Response
                {
                    RequestId = request.RequestId,
                    Success = false,
                    Error = ErrorCode.UnknownOperation,
                    ErrorMessage = $"Операция '{request.Operation}' не поддерживается."
                }
            };
        }
        catch (DomainException ex)
        {
            // Ожидаемые ошибки бизнес-логики: объект не найден / некорректные данные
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
            // Требование 8: непредвиденная ошибка сервера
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
