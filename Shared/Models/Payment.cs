namespace CarRentalSystem.Shared.Models;

public enum PaymentStatus
{
    Pending,
    Completed,
    Failed
}

public class Payment
{
    public int Id { get; set; }
    public int RentalId { get; set; }
    public decimal Amount { get; set; }
    public PaymentStatus Status { get; set; } = PaymentStatus.Pending;
    public DateTime? PaidAt { get; set; }
}
