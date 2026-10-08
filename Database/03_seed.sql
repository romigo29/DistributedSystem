INSERT INTO locations (name, city, address) VALUES
    ('Офис Прага-Центр', 'Praha', 'Wenceslas Square 1'),
    ('Офис Брно', 'Brno', 'Freedom Square 5');

INSERT INTO cars (make, model, year, licenseplate, priceperdaycents, locationid) VALUES
    ('Skoda', 'Octavia', 2022, '1AA 1111', 3500, 1),
    ('Toyota', 'Corolla', 2023, '2BB 2222', 4000, 1),
    ('Volkswagen', 'Golf', 2021, '3CC 3333', 3200, 2);

INSERT INTO customers (fullname, email, phone, driverlicensenumber) VALUES
    ('Jan Novak', 'jan.novak@example.com', '+420111222333', 'DL123456'),
    ('Petr Svoboda', 'petr.svoboda@example.com', '+420444555666', 'DL654321');
