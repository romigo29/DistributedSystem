using System.Text.Json;
using CarRentalSystem.Shared.Protocol;

namespace CarRentalSystem.Client;

public static class RequestBuilder
{
    public static Request BuildConnectRequest()
    {
        return new Request
        {
            Operation = OperationType.Connect,
            Payload = JsonSerializer.SerializeToElement(new { })
        };
    }

    public static Request BuildSearchCarRequest(string? city)
    {
        var payload = JsonSerializer.SerializeToElement(
            new SearchCarPayload(string.IsNullOrWhiteSpace(city) ? null : city));

        return new Request { Operation = OperationType.SearchCar, Payload = payload };
    }

	public static Request BuildCreateRentalRequest(
		string carId,
		string customerId,
		string startDate,
		string endDate,
		RentalExperiment experiment = RentalExperiment.None)
	{
		var payload = JsonSerializer.SerializeToElement(
			new CreateRentalPayload(
				carId, customerId, startDate, endDate, experiment));

		return new Request
		{
			Operation = OperationType.CreateRental,
			Payload = payload
		};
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

	public static Request BuildTimeRequest()
	{
		return new Request
		{
			Operation = OperationType.TimeRequest,
			Payload = JsonSerializer.SerializeToElement(new { })
		};
	}
}
