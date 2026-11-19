using System.Globalization;
using System.Text.Json;
using CarRentalSystem.Server.Cluster;
using CarRentalSystem.Server.Infrastructure;
using CarRentalSystem.Server.Storage;
using CarRentalSystem.Shared.Models;
using CarRentalSystem.Shared.Protocol;

namespace CarRentalSystem.Server;

public class RentalBusinessLogic
{
	private readonly ReplicatedRentalStorage _storage;
	private readonly object _reservationLock = new();
	private readonly TimeSpan _raceConditionDelay;
	private readonly TimeSpan _timeResponseDelay;
	private readonly IConsensusCoordinator? _consensus;

	public event Action<Car>? CarReserved;
	public event Action<Rental>? RentalCreated;
	public event Action<Rental>? RentalCancelled;
	public event Action<Rental>? CarReturned;
	public event Action<Request>? CreateRentalProcessingStarted;
	public event Action<RentalEvent>? EventOccurred;

	public RentalBusinessLogic(
		ReplicatedRentalStorage storage,
		TimeSpan? raceConditionDelay = null,
		TimeSpan? timeResponseDelay = null,
		IConsensusCoordinator? consensus = null)
	{
		_storage = storage;
		_raceConditionDelay = raceConditionDelay ?? TimeSpan.FromSeconds(10);
		_timeResponseDelay = timeResponseDelay ?? TimeSpan.Zero;
		_consensus = consensus;
	}

	public Response SearchCar(Request request)
	{
		var payload = Deserialize<SearchCarPayload>(request);
		var results = _storage.Read(
			CreateContext(request),
			db => db.SearchCars(payload.City));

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
			|| endDate < startDate)
		{
			throw new DomainException(
				ErrorCode.InvalidInput,
				"Некорректный диапазон дат аренды");
		}

		await EnsureConsensusAsync(
			request.Operation,
			$"CarId={carId}; CustomerId={customerId}; " +
			$"StartDate={startDate:yyyy-MM-dd}; EndDate={endDate:yyyy-MM-dd}");

		CreateRentalProcessingStarted?.Invoke(request);
		await Task.Delay(_raceConditionDelay);

		(Car car, Rental rental) result;

		lock (_reservationLock)
		{
			LogReservationStep(request, "LOCK");

			try
			{
				(Car car, Rental rental) CreateRentalAndPayment(
					RentalDataSession db)
				{
					LogReservationStep(request, $"Check resource: CarId={carId}");

					var car = db.GetCar(carId)
						?? throw new DomainException(
							ErrorCode.ObjectNotFound,
							"Автомобиль не найден.");

					if (!db.CustomerExists(customerId))
					{
						throw new DomainException(
							ErrorCode.ObjectNotFound,
							"Клиент не найден");
					}

					if (!car.IsAvailable)
					{
						throw new DomainException(
							ErrorCode.InvalidInput,
							"Автомобиль недоступен для аренды");
					}

					var isAvailable = !db.HasConflictingRental(
						carId,
						startDate,
						endDate);

					LogReservationStep(
						request,
						$"Available = {(isAvailable ? 1 : 0)}");

					if (!isAvailable)
					{
						throw new DomainException(
							ErrorCode.InvalidInput,
							"Автомобиль уже забронирован на выбранный период");
					}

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

				result = _storage.Write(
					CreateContext(request),
					CreateRentalAndPayment);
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

		RaiseEvent(request, RentalEventType.RentalCreated, result.rental);
		CarReserved?.Invoke(result.car);
		RentalCreated?.Invoke(result.rental);

		return Ok(request, result.rental);
	}

	public async Task<Response> CancelRentalAsync(Request request)
	{
		var payload = Deserialize<CancelRentalPayload>(request);

		if (!int.TryParse(payload.RentalId, out var rentalId))
		{
			throw new DomainException(
				ErrorCode.InvalidInput,
				"Поле 'RentalId' должно быть корректным числом");
		}

		await EnsureConsensusAsync(
			request.Operation,
			$"RentalId={rentalId}; NewStatus={RentalStatus.Cancelled}");

		var result = _storage.Write(CreateContext(request), db =>
		{
			var rental = db.GetRental(rentalId)
				?? throw new DomainException(
					ErrorCode.ObjectNotFound,
					"Аренда не найдена");

			if (rental.Status is RentalStatus.Completed or RentalStatus.Cancelled)
			{
				throw new DomainException(
					ErrorCode.InvalidInput,
					$"Аренду в статусе '{rental.Status}' отменить нельзя");
			}

			rental.Status = RentalStatus.Cancelled;
			db.SaveRental(rental);

			return rental;
		});

		RaiseEvent(request, RentalEventType.RentalCancelled, result);
		RentalCancelled?.Invoke(result);
		return Ok(request, result);
	}

	public async Task<Response> ReturnCarAsync(Request request)
	{
		var payload = Deserialize<ReturnCarPayload>(request);

		if (!int.TryParse(payload.RentalId, out var rentalId))
		{
			throw new DomainException(
				ErrorCode.InvalidInput,
				"Поле 'RentalId' должно быть корректным числом");
		}

		await EnsureConsensusAsync(
			request.Operation,
			$"RentalId={rentalId}; NewStatus={RentalStatus.Completed}");

		var returnedAt = DateTime.UtcNow;
		var result = _storage.Write(CreateContext(request), db =>
		{
			var rental = db.GetRental(rentalId)
				?? throw new DomainException(
					ErrorCode.ObjectNotFound,
					"Аренда не найдена");

			if (rental.Status is not (RentalStatus.Reserved or RentalStatus.Active))
			{
				throw new DomainException(
					ErrorCode.InvalidInput,
					$"Возврат невозможен: аренда в статусе '{rental.Status}'");
			}

			rental.Status = RentalStatus.Completed;
			rental.ActualReturnDate = returnedAt;
			rental.ReturnLocationId = rental.PickupLocationId;
			db.SaveRental(rental);
			db.CompletePayment(rental.Id, returnedAt);

			return rental;
		});

		RaiseEvent(request, RentalEventType.CarReturned, result);
		CarReturned?.Invoke(result);
		return Ok(request, result);
	}

	public async Task<Response> GetServerTimeAsync(Request request)
	{
		var serverTimeUtc = DateTime.UtcNow;

		ServerLog.Write(
			"SERVER",
			"TIME_CAPTURED",
			$"Server time = {serverTimeUtc:HH:mm:ss.fff} UTC");

		await Task.Delay(_timeResponseDelay);

		ServerLog.Write(
			"SERVER",
			"TIME_RESPONSE",
			$"Server time = {serverTimeUtc:HH:mm:ss.fff} UTC");

		return Ok(request, new TimeResponsePayload(serverTimeUtc));
	}

	private void RaiseEvent(Request request, RentalEventType eventType, Rental rental)
	{
		var rentalEvent = new RentalEvent(eventType, rental.Id, DateTimeOffset.UtcNow,
			JsonSerializer.SerializeToElement(rental))
		{
			ClientId = string.IsNullOrWhiteSpace(request.ClientId) ? "Unknown" : request.ClientId,
			RequestId = request.RequestId
		};
		EventOccurred?.Invoke(rentalEvent);
	}

	private static StorageOperationContext CreateContext(Request request)
	{
		var clientId = string.IsNullOrWhiteSpace(request.ClientId)
			? "Unknown"
			: request.ClientId;

		return new StorageOperationContext(
			clientId,
			request.Operation.ToString());
	}

	private static T Deserialize<T>(Request request)
	{
		if (request.Payload.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null)
		{
			throw new DomainException(
				ErrorCode.InvalidInput,
				"Не указано тело запроса");
		}

		try
		{
			return request.Payload.Deserialize<T>()
				?? throw new DomainException(
					ErrorCode.InvalidInput,
					"Пустое тело запроса");
		}
		catch (JsonException)
		{
			throw new DomainException(
				ErrorCode.InvalidInput,
				"Некорректный формат параметров запроса");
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

	private async Task EnsureConsensusAsync(OperationType operation, string value)
	{
		if (_consensus is null) return;

		ConsensusResult result;
		try
		{
			result = await _consensus.ProposeAsync(operation.ToString(), value);
		}
		catch (InvalidOperationException exception)
		{
			throw new DomainException(
				ErrorCode.ConsensusNotAchieved,
				$"Операция отклонена: {exception.Message}");
		}

		if (!result.Achieved)
		{
			throw new DomainException(
				ErrorCode.ConsensusNotAchieved,
				$"Консенсус не достигнут: YES={result.YesVotes}, " +
				$"требуется {result.RequiredVotes} из {result.Votes.Count}.");
		}
	}

	private static void LogReservationStep(Request request, string step)
	{
		var clientId = string.IsNullOrWhiteSpace(request.ClientId)
			? "Неизвестный"
			: request.ClientId;

		ServerLog.Write($"Клиент {clientId}", "Reserve", step);
	}
}
