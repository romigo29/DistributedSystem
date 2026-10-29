# Проверки требования 7

Тесты используют xUnit и реальную PostgreSQL. По уровню это интеграционные
тесты бизнес-логики и базы: COMMIT, ROLLBACK и конкуренция проверяются по
сохранённым данным, а не по вызовам заглушек.

Каждый тест получает отдельную схему в базе `car_rental_tests`; после теста
схема удаляется. Рабочие таблицы базы `car_rental` не используются.

## Покрытие

- Корректность операции с общим ресурсом:
  `CreateRental_ForAvailableCar_CreatesRentalWithoutChangingCarAvailabilityFlag`
  проверяет бронирование доступного автомобиля;
  `CreateRental_ForSameCarWithOverlappingPeriod_ReturnsInvalidInputError`
  проверяет отказ при пересечении дат.
- Два конкурентных запроса не получают один ресурс:
  `CreateRental_OneAvailableCar_TwoConcurrentRequestsReserveOnlyOnce` и
  `IndependentHandlers_ConcurrentBooking_HasExactlyOneWinner` проверяют одного
  победителя, один отказ и ровно одну аренду с платежом. Во втором тесте
  обработчики независимы и не разделяют объект C# `lock`.
- Успешная составная операция и сохранение после COMMIT:
  `Commit_PersistsCompleteRentalAndPaymentAfterConnectionCloses` проверяет
  явный режим Commit, связи аренды и платежа, сумму и статусы через новый
  репозиторий после закрытия соединения записи.
- Отсутствие частичных изменений после ROLLBACK:
  `FailureBetweenWrites_LeavesRentalOnlyWithoutTransaction` сравнивает одну
  ошибку между двумя записями в режимах Rollback и WithoutTransaction.
  После отката обе таблицы пусты и повторное бронирование проходит;
  без общей транзакции остаётся аренда без платежа.
- Откат не удаляет ранее зафиксированные данные:
  `Rollback_PreservesPreviouslyCommittedRentalAndPayment`.
- Ошибки внутри SQL также откатывают составные операции:
  `PaymentInsertFailure_RollsBackRentalAndDoesNotRaiseCreatedEvent` и
  `PaymentUpdateFailure_RollsBackReturn`.

## Запуск

Из каталога `DistributedSystem`, при работающем PostgreSQL:

```powershell
dotnet test Tests/Tests.csproj -m:1 -nodeReuse:false
```

База `car_rental_tests` должна существовать: при первоначальной инициализации
контейнера её создаёт `Database/04_test_database.sql`. Для другого сервера
можно задать `CAR_RENTAL_TEST_CONNECTION_STRING`; тестовая инфраструктура
всегда заменяет имя базы на `car_rental_tests`. Пользователю нужны права
создавать и удалять схемы в этой тестовой базе.

## Лабораторная 6 Pub/Sub

`PubSubTests.cs` содержит проверки маршрутизации, очередей, независимой обработки,
отказов, повторов, failover и подключения подписчика во время работы.
Эти тесты работают без PostgreSQL.

`PubSubIntegrationTests.cs` проверяет события после записи в БД и отсутствие события
при откате, отказ брокера без отмены аренды, два TCP-клиента и процесс сервера
с командами демонстрации. Для последнего теста освободите порт 5000.

Полное соответствие требованиям и сценарий защиты: [Pub/Sub](../docs/PubSub.md).
