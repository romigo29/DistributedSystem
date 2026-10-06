CREATE TABLE Locations (
    Id INTEGER PRIMARY KEY AUTOINCREMENT,
    Name TEXT NOT NULL CHECK (length(trim(Name)) > 0),
    City TEXT NOT NULL CHECK (length(trim(City)) > 0),
    Address TEXT NOT NULL CHECK (length(trim(Address)) > 0)
) STRICT;

CREATE TABLE Customers (
    Id INTEGER PRIMARY KEY AUTOINCREMENT,
    FullName TEXT NOT NULL CHECK (length(trim(FullName)) > 0),
    Email TEXT NOT NULL COLLATE NOCASE UNIQUE CHECK (length(trim(Email)) > 0),
    Phone TEXT NOT NULL CHECK (length(trim(Phone)) > 0),
    DriverLicenseNumber TEXT NOT NULL UNIQUE CHECK (length(trim(DriverLicenseNumber)) > 0)
) STRICT;

CREATE TABLE Cars (
    Id INTEGER PRIMARY KEY AUTOINCREMENT,
    Make TEXT NOT NULL CHECK (length(trim(Make)) > 0),
    Model TEXT NOT NULL CHECK (length(trim(Model)) > 0),
    Year INTEGER NOT NULL CHECK (Year BETWEEN 1886 AND 9999),
    LicensePlate TEXT NOT NULL UNIQUE CHECK (length(trim(LicensePlate)) > 0),
    PricePerDayCents INTEGER NOT NULL CHECK (PricePerDayCents > 0),
    LocationId INTEGER NOT NULL REFERENCES Locations(Id) ON DELETE RESTRICT,
    IsAvailable INTEGER NOT NULL DEFAULT 1 CHECK (IsAvailable IN (0, 1))
) STRICT;

CREATE TABLE Rentals (
    Id INTEGER PRIMARY KEY AUTOINCREMENT,
    CarId INTEGER NOT NULL REFERENCES Cars(Id) ON DELETE RESTRICT,
    CustomerId INTEGER NOT NULL REFERENCES Customers(Id) ON DELETE RESTRICT,
    PickupLocationId INTEGER NOT NULL REFERENCES Locations(Id) ON DELETE RESTRICT,
    ReturnLocationId INTEGER REFERENCES Locations(Id) ON DELETE RESTRICT,
    StartDate TEXT NOT NULL CHECK (length(StartDate) = 10 AND date(StartDate, '+0 days') IS NOT NULL AND date(StartDate, '+0 days') = StartDate),
    EndDate TEXT NOT NULL CHECK (length(EndDate) = 10 AND date(EndDate, '+0 days') IS NOT NULL AND date(EndDate, '+0 days') = EndDate),
    ActualReturnDate TEXT,
    Status INTEGER NOT NULL DEFAULT 0 CHECK (Status IN (0, 1, 2, 3)),
    CHECK (EndDate >= StartDate),
    CHECK ((Status = 2 AND ActualReturnDate IS NOT NULL) OR (Status <> 2 AND ActualReturnDate IS NULL))
) STRICT;

CREATE TABLE Payments (
    Id INTEGER PRIMARY KEY AUTOINCREMENT,
    RentalId INTEGER NOT NULL UNIQUE REFERENCES Rentals(Id) ON DELETE RESTRICT,
    AmountCents INTEGER NOT NULL CHECK (AmountCents > 0),
    Status INTEGER NOT NULL DEFAULT 0 CHECK (Status IN (0, 1, 2)),
    PaidAt TEXT,
    CHECK ((Status = 1 AND PaidAt IS NOT NULL) OR (Status <> 1 AND PaidAt IS NULL))
) STRICT;

