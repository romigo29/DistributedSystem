using CarRentalSystem.Shared.Models;
using NpgsqlTypes;

namespace CarRentalSystem.Server.Storage;

public sealed partial class RentalDataSession
{
	public sealed record ReplicationSnapshot(List<Car> Cars, List<Rental> Rentals, List<Payment> Payments);

	public ReplicationSnapshot ExportReplicationSnapshot()
	{
		return new ReplicationSnapshot(
			SearchCars(null),
			GetRentals(),
			GetPayments());
	}

	public void ReplaceReplicationSnapshot(ReplicationSnapshot snapshot)
	{
		ExecuteProcedure("clear_replication_data");

		foreach (var car in snapshot.Cars)
			RestoreCar(car);

		foreach (var rental in snapshot.Rentals)
			RestoreRental(rental);

		foreach (var payment in snapshot.Payments)
			RestorePayment(payment);

		ExecuteProcedure("reset_replication_sequences");
	}

	private void RestoreCar(Car car)
	{
		using var command = CreateProcedure("restore_replication_car");
		command.Parameters.AddWithValue("p_id", car.Id);
		command.Parameters.AddWithValue("p_make", car.Make);
		command.Parameters.AddWithValue("p_model", car.Model);
		command.Parameters.AddWithValue("p_year", car.Year);
		command.Parameters.AddWithValue("p_license_plate", car.LicensePlate);
		command.Parameters.AddWithValue(
			"p_price_per_day_cents",
			ToCents(car.PricePerDay));
		command.Parameters.AddWithValue("p_location", car.LocationId);
		command.Parameters.AddWithValue("p_is_available", car.IsAvailable);
		command.ExecuteNonQuery();
	}

	private void RestoreRental(Rental rental)
	{
		using var command = CreateProcedure("restore_replication_rental");
		command.Parameters.AddWithValue("p_id", rental.Id);
		command.Parameters.AddWithValue("p_car", rental.CarId);
		command.Parameters.AddWithValue("p_customer", rental.CustomerId);
		command.Parameters.AddWithValue(
			"p_pickup_location",
			rental.PickupLocationId);
		command.Parameters.AddWithValue(
			"p_return_location",
			NpgsqlDbType.Integer,
			(object?)rental.ReturnLocationId ?? DBNull.Value);
		command.Parameters.AddWithValue(
			"p_start_date",
			NpgsqlDbType.Date,
			rental.StartDate);
		command.Parameters.AddWithValue(
			"p_end_date",
			NpgsqlDbType.Date,
			rental.EndDate);
		command.Parameters.AddWithValue(
			"p_actual_return_date",
			NpgsqlDbType.TimestampTz,
			(object?)rental.ActualReturnDate ?? DBNull.Value);
		command.Parameters.AddWithValue("p_status", (int)rental.Status);
		command.ExecuteNonQuery();
	}

	private void RestorePayment(Payment payment)
	{
		using var command = CreateProcedure("restore_replication_payment");
		command.Parameters.AddWithValue("p_id", payment.Id);
		command.Parameters.AddWithValue("p_rental", payment.RentalId);
		command.Parameters.AddWithValue(
			"p_amount_cents",
			ToCents(payment.Amount));
		command.Parameters.AddWithValue("p_status", (int)payment.Status);
		command.Parameters.AddWithValue(
			"p_paid_at",
			NpgsqlDbType.TimestampTz,
			(object?)payment.PaidAt ?? DBNull.Value);
		command.ExecuteNonQuery();
	}

	private void ExecuteProcedure(string name)
	{
		using var command = CreateProcedure(name);
		command.ExecuteNonQuery();
	}
}
