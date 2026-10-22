namespace CarRentalSystem.Shared.Protocol;

public record SearchCarPayload(string? City);

public record CreateRentalPayload(
	string CarId,
	string CustomerId,
	string StartDate,
	string EndDate);

public record CancelRentalPayload(string RentalId);

public record ReturnCarPayload(string RentalId);

public record TimeResponsePayload(DateTime ServerTimeUtc);




