using System.Globalization;
using System.Text.Json;
using CarRentalSystem.Server.Storage;
using CarRentalSystem.Shared.Models;
using CarRentalSystem.Shared.Protocol;

namespace CarRentalSystem.Server;

public class RentalBusinessLogic
{
    private readonly PostgresRentalRepository _repo;

	private readonly object _reservationLock = new();

	private readonly TimeSpan _raceConditionDelay;

    public event Action<Car>? CarReserved;
    public event Action<Rental>? RentalCreated;
    public event Action<Rental>? RentalCancelled;
    public event Action<Rental>? CarReturned;

    public event Action<Request>? CreateRentalProcessingStarted;

    private readonly TimeSpan _timeResponseDelay;

    public RentalBusinessLogic(PostgresRentalRepository repo, TimeSpan? raceConditionDelay = null, TimeSpan? timeResponseDelay = null)
    {
        _repo = repo;
        _raceConditionDelay = raceConditionDelay ?? TimeSpan.FromSeconds(10);
        _timeResponseDelay = timeResponseDelay ?? TimeSpan.Zero;
    }

    public Response SearchCar(Request request)
    {
        var payload = Deserialize<SearchCarPayload>(request);

        var results = _repo.Read(db => db.SearchCars(payload.City));

        return Ok(request, results);
    }

    public Response CreateRental(Request request) =>
        CreateRentalAsync(request).GetAwaiter().GetResult();

    public async Task<Response> CreateRentalAsync(Request request)
    {
        var payload = Deserialize<CreateRentalPayload>(request);

		if (!Enum.IsDefined(typeof(RentalExperiment), payload.Experiment))
			throw new DomainException(
				ErrorCode.InvalidInput, "Неизвестный режим эксперимента");

		var useTransaction =
			payload.Experiment != RentalExperiment.WithoutTransaction;

		var simulateFailure =
			payload.Experiment is RentalExperiment.WithoutTransaction
				or RentalExperiment.Rollback;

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

                    if (simulateFailure)
                    {
                        LogReservationStep(request, "Искусственная ошибка перед созданием платежа");

                        throw new InvalidOperationException(
                            "Эксперимент: ошибка между созданием аренды и платежа");
                    }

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

                LogReservationStep(
                    request,
                    useTransaction ? "Режим: транзакция" : "Режим: без общей транзакции");

				result = useTransaction
	                    ? _repo.Write(CreateRentalAndPayment)
	                    : _repo.WriteWithoutTransaction(CreateRentalAndPayment);

				LogReservationStep(
					request,
					useTransaction ? "COMMIT / SUCCESS" : "SUCCESS");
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

        var result = _repo.Write(db =>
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

        var result = _repo.Write(db =>
        {
            var rental = db.GetRental(rentalId)
                ?? throw new DomainException(ErrorCode.ObjectNotFound, "Аренда не найдена");
            if (rental.Status is not (RentalStatus.Reserved or RentalStatus.Active))
                throw new DomainException(ErrorCode.InvalidInput,
                    $"Возврат невозможен: аренда в статусе '{rental.Status}'");
            var returnedAt = DateTime.UtcNow;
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
}
