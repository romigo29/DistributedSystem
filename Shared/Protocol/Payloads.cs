namespace CarRentalSystem.Shared.Protocol;

// Payload-модели описывают "тело" запроса/ответа для каждой операции.
// Используются и клиентом (RequestBuilder), и сервером (BusinessLogic),
// чтобы формат сообщений не расходился между компонентами.

public record SearchCarPayload(string? City);

public record CreateRentalPayload(string CarId, string CustomerId, string StartDate, string EndDate);

public record CancelRentalPayload(string RentalId);

public record ReturnCarPayload(string RentalId);
