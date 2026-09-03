using System.Text.Json;
using CarRentalSystem.Shared.Protocol;

namespace CarRentalSystem.Client;

/// <summary>
/// Формирует объекты Request для каждой из 4 операций варианта
/// (SearchCar, CreateRental, CancelRental, ReturnCar).
/// </summary>
public static class RequestBuilder
{
    public static Request BuildSearchCarRequest(string? city)
    {
        var payload = JsonSerializer.SerializeToElement(
            new SearchCarPayload(string.IsNullOrWhiteSpace(city) ? null : city));

        return new Request { Operation = OperationType.SearchCar, Payload = payload };
    }

    public static Request BuildCreateRentalRequest(string carId, string customerId, string startDate, string endDate)
    {
        var payload = JsonSerializer.SerializeToElement(
            new CreateRentalPayload(carId, customerId, startDate, endDate));

        return new Request { Operation = OperationType.CreateRental, Payload = payload };
    }

    public static Request BuildCancelRentalRequest(string rentalId)
    {
        var payload = JsonSerializer.SerializeToElement(new CancelRentalPayload(rentalId));
        return new Request { Operation = OperationType.CancelRental, Payload = payload };
    }

    public static Request BuildReturnCarRequest(string rentalId)
    {
        var payload = JsonSerializer.SerializeToElement(new ReturnCarPayload(rentalId));
        return new Request { Operation = OperationType.ReturnCar, Payload = payload };
    }
}
