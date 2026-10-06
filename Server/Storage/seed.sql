INSERT INTO Locations (Id, Name, City, Address) VALUES
    (1, 'Офис Прага-Центр', 'Praha', 'Wenceslas Square 1'),
    (2, 'Офис Брно', 'Brno', 'Freedom Square 5');

INSERT INTO Cars (Id, Make, Model, Year, LicensePlate, PricePerDayCents, LocationId) VALUES
    (1, 'Skoda', 'Octavia', 2022, '1AA 1111', 3500, 1),
    (2, 'Toyota', 'Corolla', 2023, '2BB 2222', 4000, 1),
    (3, 'Volkswagen', 'Golf', 2021, '3CC 3333', 3200, 2);

-- В исходном наборе Customer 2 дублировал email и водительское удостоверение Customer 1.
INSERT INTO Customers (Id, FullName, Email, Phone, DriverLicenseNumber) VALUES
    (1, 'Jan Novak', 'jan.novak@example.com', '+420111222333', 'DL123456'),
    (2, 'Petr Svoboda', 'petr.svoboda@example.com', '+420444555666', 'DL654321');
