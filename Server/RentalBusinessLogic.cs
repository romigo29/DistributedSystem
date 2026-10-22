using System.Globalization;
using System.Text.Json;
using CarRentalSystem.Server.Storage;
using CarRentalSystem.Shared.Models;
using CarRentalSystem.Shared.Protocol;
using static CarRentalSystem.Server.Storage.PostgresRentalRepository;

namespace CarRentalSystem.Server;

public class RentalBusinessLogic
{
	private readonly PostgresRentalRepository _primary;
	private readonly PostgresRentalRepository? _replica;
	private readonly object _replicationLock = new();

	private readonly object _reservationLock = new();

	private readonly TimeSpan _raceConditionDelay;

    public event Action<Car>? CarReserved;
    public event Action<Rental>? RentalCreated;
    public event Action<Rental>? RentalCancelled;
    public event Action<Rental>? CarReturned;

    public event Action<Request>? CreateRentalProcessingStarted;

    private readonly TimeSpan _timeResponseDelay;

	public RentalBusinessLogic(
	  PostgresRentalRepository primary,
	  TimeSpan? raceConditionDelay = null,
	  TimeSpan? timeResponseDelay = null,
	  PostgresRentalRepository? replica = null)
	{
		_primary = primary;
		_replica = replica;
		_raceConditionDelay =
			raceConditionDelay ?? TimeSpan.FromSeconds(10);
		_timeResponseDelay =
			timeResponseDelay ?? TimeSpan.Zero;
	}

	public Response SearchCar(Request request)
	{
		var payload = Deserialize<SearchCarPayload>(request);

		var repository = GetAvailableRepository(request);

		var results = repository.Read(
			db => db.SearchCars(payload.City));

		Log("Request -> SUCCESS");

		return Ok(request, results);
	}

	public async Task<Response> CreateRentalAsync(Request request)
    {
        var payload = Deserialize<CreateRentalPayload>(request);

		if (!int.TryParse(payload.CarId, out var carId))
        {
            throw new DomainException(
                ErrorCode.InvalidInput,
                "Поле 'CarId' должно быть корректным числом");
        }

        if (!int.TryParse(payload.CustomerId, out var customerId))
        {
            throw new DomainException(
                ErrorCode.InvalidInput,
                "Поле 'CustomerId' должно быть корректным числом");
        }

		if (!DateTime.TryParseExact(
                payload.StartDate,
                "dd.MM.yyyy",
                CultureInfo.InvariantCulture,
                DateTimeStyles.None,
                out var startDate)
            ||
            !DateTime.TryParseExact(
                payload.EndDate,
                "dd.MM.yyyy",
                CultureInfo.InvariantCulture,
                DateTimeStyles.None,
                out var endDate)
            ||
            endDate < startDate)
        {
            throw new DomainException(
                ErrorCode.InvalidInput,
                "Некорректный диапазон дат аренды");
        }

        CreateRentalProcessingStarted?.Invoke(request);
        await Task.Delay(_raceConditionDelay);

		(Car car, Rental rental) result;

		lock (_reservationLock)
		{
			LogReservationStep(request, "LOCK");

            try
            {
                (Car car, Rental rental) CreateRentalAndPayment(RentalDataSession db)
                {
                    LogReservationStep(request, $"Check resource: CarId={carId}");

                    var car = db.GetCar(carId)
                        ?? throw new DomainException(
                            ErrorCode.ObjectNotFound, "Автомобиль не найден.");

                    if (!db.CustomerExists(customerId))
                        throw new DomainException(
                            ErrorCode.ObjectNotFound, "Клиент не найден");

                    if (!car.IsAvailable)
                        throw new DomainException(
                            ErrorCode.InvalidInput, "Автомобиль недоступен для аренды");

                    var isAvailable = !db.HasConflictingRental(
                        carId, startDate, endDate);

                    LogReservationStep(
                        request, $"Available = {(isAvailable ? 1 : 0)}");

                    if (!isAvailable)
                        throw new DomainException(
                            ErrorCode.InvalidInput,
                            "Автомобиль уже забронирован на выбранный период");

                    var rental = new Rental
                    {
                        CarId = carId,
                        CustomerId = customerId,
                        PickupLocationId = car.LocationId,
                        StartDate = startDate,
                        EndDate = endDate,
                        Status = RentalStatus.Reserved
                    };

                    db.AddRental(rental);

                    LogReservationStep(request, $"Аренда №{rental.Id} добавлена");

                    var payment = new Payment
                    {
                        RentalId = rental.Id,
                        Amount = ((endDate - startDate).Days + 1) * car.PricePerDay,
                        Status = PaymentStatus.Pending
                    };

                    db.AddPayment(payment);
                    rental.PaymentId = payment.Id;

                    return (car, rental);
                }

                result = WriteReplicated(request, CreateRentalAndPayment);
	                    
			}
			catch
			{
				LogReservationStep(request, "FAIL");
				throw;
			}
			finally
			{
				LogReservationStep(request, "UNLOCK");
			}
		}

		CarReserved?.Invoke(result.car);
        RentalCreated?.Invoke(result.rental);

        return Ok(request, result.rental);
    }

    public Response CancelRental(Request request)
    {
        var payload = Deserialize<CancelRentalPayload>(request);

        if (!int.TryParse(payload.RentalId, out var rentalId))
        {
            throw new DomainException(ErrorCode.InvalidInput, "Поле 'RentalId' должно быть корректным числом");
        }

        var result = WriteReplicated(request, db =>
        {
            var rental = db.GetRental(rentalId)
                ?? throw new DomainException(ErrorCode.ObjectNotFound, "Аренда не найдена");
            if (rental.Status is RentalStatus.Completed or RentalStatus.Cancelled)
                throw new DomainException(ErrorCode.InvalidInput,
                    $"Аренду в статусе '{rental.Status}' отменить нельзя");
            rental.Status = RentalStatus.Cancelled;
            db.SaveRental(rental);
            return rental;
        });

        RentalCancelled?.Invoke(result);

        return Ok(request, result);
    }

    public Response ReturnCar(Request request)
    {
        var payload = Deserialize<ReturnCarPayload>(request);

        if (!int.TryParse(payload.RentalId, out var rentalId))
        {
            throw new DomainException(
                ErrorCode.InvalidInput,
                "Поле 'RentalId' должно быть корректным числом");
        }

		var returnedAt = DateTime.UtcNow;

		var result = WriteReplicated(request, db =>
        {
            var rental = db.GetRental(rentalId)
                ?? throw new DomainException(ErrorCode.ObjectNotFound, "Аренда не найдена");
            if (rental.Status is not (RentalStatus.Reserved or RentalStatus.Active))
                throw new DomainException(ErrorCode.InvalidInput,
                    $"Возврат невозможен: аренда в статусе '{rental.Status}'");
            rental.Status = RentalStatus.Completed;
            rental.ActualReturnDate = returnedAt;
            rental.ReturnLocationId = rental.PickupLocationId;
            db.SaveRental(rental);
            db.CompletePayment(rental.Id, returnedAt);
            return rental;
        });

        CarReturned?.Invoke(result);

        return Ok(request, result);
    }

    public async Task<Response> GetServerTimeAsync(Request request)
    {
        var serverTimeUtc = DateTime.UtcNow;

        Console.WriteLine(
            $"[{DateTime.Now:HH:mm:ss.fff}] SERVER -> TIME_CAPTURED; " +
            $"Server time = {serverTimeUtc:HH:mm:ss.fff} UTC");

        await Task.Delay(_timeResponseDelay);

        Console.WriteLine(
            $"[{DateTime.Now:HH:mm:ss.fff}] SERVER -> TIME_RESPONSE; " +
            $"Server time = {serverTimeUtc:HH:mm:ss.fff} UTC");

        return Ok(request, new TimeResponsePayload(serverTimeUtc));
    }

    private static T Deserialize<T>(Request request)
    {
		if (request.Payload.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null)
			throw new DomainException(
				ErrorCode.InvalidInput, "Не указано тело запроса");
		try
        {
            return request.Payload.Deserialize<T>() ??
                throw new DomainException(ErrorCode.InvalidInput, "Пустое тело запроса");
        }
        catch (JsonException)
        {
            throw new DomainException(ErrorCode.InvalidInput, "Некорректный формат параметров запроса");
        }
    }

    private static Response Ok<T>(Request request, T data)
    {
        return new Response
        {
            RequestId = request.RequestId,
            Success = true,
            Data = JsonSerializer.SerializeToElement(data)
        };
    }

	private static void LogReservationStep(Request request, string step)
	{
		var clientId = string.IsNullOrWhiteSpace(request.ClientId)
			? "Неизвестный"
			: request.ClientId;

		Console.WriteLine(
			$"[{DateTime.Now:HH:mm:ss.fff}] Клиент {clientId} -> Reserve: {step}");
	}

	private T WriteReplicated<T>(
		Request request,
		Func<RentalDataSession, T> operation)
	{
		lock (_replicationLock)
		{
			if (_replica is null)
				return _primary.Write(operation);

			var repository = GetAvailableRepository(request);

			if (ReferenceEquals(repository, _replica))
				return WriteToReplica(operation);

			var primaryBefore = CreateSnapshot(_primary);
			var replicaBefore = CreateSnapshot(_replica);

			var clientId = string.IsNullOrWhiteSpace(request.ClientId)
				? "Unknown"
				: request.ClientId;

			Log($"Client {clientId} -> {request.Operation}");

			T result;

			try
			{
				Log($"Primary -> UPDATE; State={GetState(_primary)}");

				result = _primary.Write(operation);

				Log("Primary -> SUCCESS; State=AVAILABLE");
			}
			catch
			{
				Log($"Primary -> FAIL; State={GetState(_primary)}");
				throw;
			}

			Log("Replication -> START");

			try
			{
				Log($"Replica -> UPDATE; State={GetState(_replica)}");

				_replica.Write(operation);

				Log("Replica -> SUCCESS; State=AVAILABLE");
				Log("Replication -> SUCCESS");
			}
			catch
			{
				Log($"Replica -> FAIL; State={GetState(_replica)}");
				Log("Replication -> FAIL");
				throw;
			}

			var primaryAfter = CreateSnapshot(_primary);
			var replicaAfter = CreateSnapshot(_replica);

			Log(
				$"Primary -> DATA: " +
				$"\nBEFORE REPLICA {primaryBefore.Summary} -> \nAFTER REPLICA {primaryAfter.Summary}");

			Log(
				$"Replica -> DATA: " +
				$"\nBEFORE REPLICA {replicaBefore.Summary} -> \nAFTER REPLICA {replicaAfter.Summary}");

			var copiesAreEqual =
				primaryAfter.Data == replicaAfter.Data;

			Log(
				$"Consistency -> " +
				$"{(copiesAreEqual
					? "PRIMARY = REPLICA"
					: "PRIMARY != REPLICA")}");

			if (!copiesAreEqual)
			{
				throw new InvalidOperationException(
					"После репликации данные Primary и Replica различаются.");
			}

			return result;
		}
	}

	private static (string Data, string Summary) CreateSnapshot(
	PostgresRentalRepository repository)
	{
		return repository.Read(db =>
		{
			var cars = db.SearchCars(null);
			var rentals = db.GetRentals();
			var payments = db.GetPayments();

			var rentalStates = string.Join(
				", ",
				rentals.Select(r => $"{r.Id}:{r.Status}"));

			var paymentStates = string.Join(
				", ",
				payments.Select(p => $"{p.Id}:{p.Status}"));

			var data = JsonSerializer.Serialize(new
			{
				Cars = cars,
				Rentals = rentals,
				Payments = payments
			});

			var summary =
				$"Cars={cars.Count}; " +
				$"Rentals=[{rentalStates}]; " +
				$"Payments=[{paymentStates}]";

			return (Data: data, Summary: summary);
		});
	}

	private T WriteToReplica<T>(
	Func<RentalDataSession, T> operation)
	{
		if (_replica is null)
		{
			throw new InvalidOperationException(
				"Replica не настроена.");
		}

		var replicaBefore = CreateSnapshot(_replica);

		try
		{
			Log("Replica -> UPDATE; State=AVAILABLE");

			var result = _replica.Write(operation);

			Log("Replica -> SUCCESS; State=AVAILABLE");

			var replicaAfter = CreateSnapshot(_replica);

			Log(
				$"Replica -> DATA: " +
				$"{replicaBefore.Summary} -> " +
				$"{replicaAfter.Summary}");

			Log(
				"Consistency -> CHECK DEFERRED; " +
				"Primary=UNAVAILABLE");

			Log("Request -> SUCCESS");

			return result;
		}
		catch
		{
			Log($"Replica -> FAIL; State={GetState(_replica)}");
			Log("Request -> FAIL");
			throw;
		}
	}

	private static string GetState(
		PostgresRentalRepository repository)
	{
		try
		{
			repository.CheckConnection();
			return "AVAILABLE";
		}
		catch
		{
			return "UNAVAILABLE";
		}
	}

	private PostgresRentalRepository GetAvailableRepository(
	Request request)
	{
		var clientId = string.IsNullOrWhiteSpace(request.ClientId)
			? "Unknown"
			: request.ClientId;

		Log(
			$"Request received: Client {clientId} -> " +
			$"{request.Operation}");

		Log("Primary -> CHECK");

		var primaryState = _primary.GetState();

		Log(
			$"Primary -> " +
			$"{primaryState.ToString().ToUpperInvariant()}");

		if (primaryState == StorageState.Available)
		{
			return _primary;
		}

		Log("Failover -> START");
		Log("Replica -> CHECK");

		if (_replica is null)
		{
			Log("Replica -> UNAVAILABLE");
			Log("Failover -> FAIL");

			throw new InvalidOperationException(
				"Failover невозможен: Replica не настроена.");
		}

		var replicaState = _replica.GetState();

		Log(
			$"Replica -> " +
			$"{replicaState.ToString().ToUpperInvariant()}");

		if (replicaState == StorageState.Unavailable)
		{
			Log("Failover -> FAIL");

			throw new InvalidOperationException(
				"Primary и Replica недоступны.");
		}

		Log("Request redirected to Replica");

		return _replica;
	}

	private static void Log(string message)
	{
		Console.WriteLine(
			$"[{DateTime.Now:HH:mm:ss.fff}] {message}");
	}
}
