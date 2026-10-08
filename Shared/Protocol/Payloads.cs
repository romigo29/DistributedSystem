namespace CarRentalSystem.Shared.Protocol;

public record SearchCarPayload(string? City);

public record CreateRentalPayload(
	string CarId,
	string CustomerId,
	string StartDate,
	string EndDate,
	RentalExperiment Experiment = RentalExperiment.None);

public record CancelRentalPayload(string RentalId);

public record ReturnCarPayload(string RentalId);

public record TimeResponsePayload(DateTime ServerTimeUtc);

public enum RentalExperiment
{
	None,
	WithoutTransaction,
	Commit,
	Rollback
}


