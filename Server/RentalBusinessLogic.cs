using System.Globalization;
using System.Text.Json;
using CarRentalSystem.Server.Storage;
using CarRentalSystem.Shared.Models;
using CarRentalSystem.Shared.Protocol;

namespace CarRentalSystem.Server;

public class RentalBusinessLogic
{
	private readonly InMemoryRepository _repo;
	private readonly TimeSpan _raceConditionDelay;

	public event Action<Car>? CarReserved;
	public event Action<Rental>? RentalCreated;
	public event Action<Rental>? RentalCancelled;
	public event Action<Rental>? CarReturned;
	/// <summary>
	/// Сигнал для наблюдения за моментом, когда запрос на создание аренды
	/// прошёл проверку и начал выполняться. Не изменяет бизнес-состояние.
	/// </summary>
	public event Action<Request>? CreateRentalProcessingStarted;

	public RentalBusinessLogic(InMemoryRepository repo, TimeSpan? raceConditionDelay = null)
	{
		_repo = repo;
		_raceConditionDelay = raceConditionDelay ?? TimeSpan.FromSeconds(10);
	}

	public Response SearchCar(Request request)
	{
		var payload = Deserialize<SearchCarPayload>(request);

		var results = _repo.Cars
			.Where(c => string.IsNullOrWhiteSpace(payload.City)
						|| _repo.Locations.Any(l =>
							l.Id == c.LocationId &&
							l.City.Equals(
								payload.City,
								StringComparison.OrdinalIgnoreCase)))
			.ToList();

		return Ok(request, results);
	}

	public Response CreateRental(Request request) =>
		CreateRentalAsync(request).GetAwaiter().GetResult();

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

		var car = FindOrThrow(
			_repo.Cars,
			c => c.Id == carId,
			"Автомобиль не найден.");

		var customer = FindOrThrow(
			_repo.Customers,
			c => c.Id == customerId,
			"Клиент не найден");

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

		if (HasConflictingRental(car.Id, startDate, endDate))
		{
			throw new DomainException(
				ErrorCode.InvalidInput,
				"Автомобиль уже забронирован на выбранный период");
		}

		CreateRentalProcessingStarted?.Invoke(request);

		//намеренная пауза
		await Task.Delay(_raceConditionDelay);

		var rental = new Rental
		{
			Id = _repo.Rentals.Count == 0
				? 1
				: _repo.Rentals.Max(r => r.Id) + 1,

			CarId = car.Id,
			CustomerId = customer.Id,
			PickupLocationId = car.LocationId,
			StartDate = startDate,
			EndDate = endDate,
			Status = RentalStatus.Reserved
		};

		var days = (endDate - startDate).Days + 1;

		var payment = new Payment
		{
			Id = _repo.Payments.Count == 0
				? 1
				: _repo.Payments.Max(p => p.Id) + 1,

			RentalId = rental.Id,
			Amount = days * car.PricePerDay,
			Status = PaymentStatus.Pending
		};

		rental.PaymentId = payment.Id;

		_repo.Rentals.Add(rental);
		_repo.Payments.Add(payment);

		CarReserved?.Invoke(car);
		RentalCreated?.Invoke(rental);

		return Ok(request, rental);
	}

	public Response CancelRental(Request request)
	{
		var payload = Deserialize<CancelRentalPayload>(request);

		if (!int.TryParse(payload.RentalId, out var rentalId))
		{
			throw new DomainException(ErrorCode.InvalidInput, "Поле 'RentalId' должно быть корректным числом");
		}

		var rental = FindOrThrow(_repo.Rentals, r => r.Id == rentalId, "Аренда не найдена");

		if (rental.Status is RentalStatus.Completed or RentalStatus.Cancelled)
		{
			throw new DomainException(
				ErrorCode.InvalidInput,
				$"Аренду в статусе '{rental.Status}' отменить нельзя");
		}

		rental.Status = RentalStatus.Cancelled;

		RentalCancelled?.Invoke(rental);

		return Ok(request, rental);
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

		var rental = FindOrThrow(
			_repo.Rentals,
			r => r.Id == rentalId,
			"Аренда не найдена");

		if (rental.Status is not (RentalStatus.Reserved or RentalStatus.Active))
		{
			throw new DomainException(
				ErrorCode.InvalidInput,
				$"Возврат невозможен: аренда в статусе '{rental.Status}'");
		}

		rental.Status = RentalStatus.Completed;
		rental.ActualReturnDate = DateTime.UtcNow;

		if (rental.PaymentId is int paymentId)
		{
			var payment = _repo.Payments
				.FirstOrDefault(p => p.Id == paymentId);

			if (payment is not null)
			{
				payment.Status = PaymentStatus.Completed;
				payment.PaidAt = DateTime.UtcNow;
			}
		}

		CarReturned?.Invoke(rental);

		return Ok(request, rental);
	}

	private static T Deserialize<T>(Request request)
	{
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

	private bool HasConflictingRental(int carId, DateTime startDate, DateTime endDate)
	{
		return _repo.Rentals.Any(rental =>
			rental.CarId == carId &&
			rental.Status is RentalStatus.Reserved or RentalStatus.Active &&
			startDate <= rental.EndDate && rental.StartDate <= endDate);
	}

	private static TEntity FindOrThrow<TEntity>(List<TEntity> source, Func<TEntity, bool> predicate, string notFoundMessage)
	{
		return source.FirstOrDefault(predicate)
			   ?? throw new DomainException(
				   ErrorCode.ObjectNotFound,
				   notFoundMessage);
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
}
