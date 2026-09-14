namespace CarRentalSystem.Shared.Models;

public enum RentalStatus
{
    Reserved,      
    Active,        
    Completed,     
    Cancelled      
}

public class Rental
{
    public int Id { get; set; }
    public int CarId { get; set; }
    public int CustomerId { get; set; }
    public int PickupLocationId { get; set; }
    public int? ReturnLocationId { get; set; }

    public DateTime StartDate { get; set; }
    public DateTime EndDate { get; set; }
    public DateTime? ActualReturnDate { get; set; }

    public RentalStatus Status { get; set; } = RentalStatus.Reserved;
    public int? PaymentId { get; set; }
}
