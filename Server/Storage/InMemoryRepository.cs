using CarRentalSystem.Shared.Models;

namespace CarRentalSystem.Server.Storage;

/// <summary>
/// Временное хранилище данных (требование 6: БД подключать не обязательно).
/// Хранит сущности варианта в коллекциях в памяти процесса сервера.
/// </summary>
public class InMemoryRepository
{
    public List<Car> Cars { get; } = new();
    public List<Customer> Customers { get; } = new();
    public List<Location> Locations { get; } = new();
    public List<Rental> Rentals { get; } = new();
    public List<Payment> Payments { get; } = new();

    /// <summary>Наполняет хранилище тестовыми данными для ручной проверки и тестов.</summary>
    public void SeedTestData()
    {
        var praha = new Location { Id = 1, Name = "Офис Прага-Центр", City = "Praha", Address = "Wenceslas Square 1" };
        var brno = new Location { Id = 2, Name = "Офис Брно", City = "Brno", Address = "Freedom Square 5" };
        Locations.AddRange(new[] { praha, brno });

        Cars.AddRange(new[]
        {
            new Car { Id = 1, Make = "Skoda", Model = "Octavia", Year = 2022, LicensePlate = "1AA 1111", PricePerDay = 35m, LocationId = praha.Id, IsAvailable = true },
            new Car { Id = 2, Make = "Toyota", Model = "Corolla", Year = 2023, LicensePlate = "2BB 2222", PricePerDay = 40m, LocationId = praha.Id, IsAvailable = true },
            new Car { Id = 3, Make = "Volkswagen", Model = "Golf", Year = 2021, LicensePlate = "3CC 3333", PricePerDay = 32m, LocationId = brno.Id, IsAvailable = true },
        });

        Customers.Add(new Customer
        {
            Id = 1,
            FullName = "Jan Novak",
            Email = "jan.novak@example.com",
            Phone = "+420111222333",
            DriverLicenseNumber = "DL123456"
        });
    }
}
