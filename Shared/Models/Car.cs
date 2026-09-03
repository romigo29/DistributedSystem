namespace CarRentalSystem.Shared.Models;

/// <summary>
/// Автомобиль, доступный для аренды.
/// </summary>
public class Car
{
    public int Id { get; set; }
    public string Make { get; set; } = string.Empty;      // марка, напр. "Toyota"
    public string Model { get; set; } = string.Empty;     // модель, напр. "Corolla"
    public int Year { get; set; }
    public string LicensePlate { get; set; } = string.Empty;
    public decimal PricePerDay { get; set; }
    public int LocationId { get; set; }                  // текущее местоположение автомобиля
    public bool IsAvailable { get; set; } = true;
}
