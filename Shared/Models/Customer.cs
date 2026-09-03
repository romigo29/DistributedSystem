namespace CarRentalSystem.Shared.Models;

/// <summary>
/// Клиент, оформляющий аренду автомобиля.
/// </summary>
public class Customer
{
    public int Id { get; set; }
    public string FullName { get; set; } = string.Empty;
    public string Email { get; set; } = string.Empty;
    public string Phone { get; set; } = string.Empty;
    public string DriverLicenseNumber { get; set; } = string.Empty;
}
