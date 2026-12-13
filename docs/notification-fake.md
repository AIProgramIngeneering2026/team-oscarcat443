# Пункт 6.6. Управляемый fake-сервис и запуск контрактных тестов

Внешний сервис уведомлений в контрактных тестах заменяется управляемым fake,
который поднимается как настоящий HTTP-сервис прямо внутри тестового процесса —
никаких учётных данных провайдера и внешнего доступа не нужно.

## Fake-сервис

`FakeNotificationApi` из `tests/Oscar.Sla.Testing`:

- запускает Kestrel на случайном свободном порту loopback (`http://127.0.0.1:0`);
- реализует контрактный endpoint `POST /notifications` по
  [notification-contract.md](notification-contract.md);
- предоставляет плоскость управления, чтобы тест воспроизводил любой ответ:
  - `POST /__control/responses` — задать `default`-поведение и очередь поведений
    (каждый запрос снимает следующее поведение из очереди, затем действует default);
  - `GET /__control/state` — количество запросов и записанные запросы (тело,
    `Idempotency-Key`, `Content-Type`);
  - поведение включает HTTP-статус, `Content-Type`, тело и задержку ответа.

Тем самым fake воспроизводит и успешный ответ (`201` + `{"accepted":true}`), и
сбои: неверный статус, отсутствие/неверный заголовок, отказ в содержимом,
медленный/зависший ответ и последовательность временных сбоев для повторов.

## Запуск контрактных тестов одной командой

Из корня репозитория, без Docker и без учётных данных провайдера:

```bash
dotnet test tests/Oscar.Sla.Infrastructure.Tests --filter "FullyQualifiedName~NotificationContractIntegrationTests"
```

Эти тесты обращаются к fake по `http://127.0.0.1:<порт>`, поэтому доступны из
чистого клона. Тот же набор исполняется и в CI: GitHub Actions шаг
`dotnet test Oscar.Sla.slnx` (`.github/workflows/tests.yml`) включает
`Oscar.Sla.Infrastructure.Tests`, база PostgreSQL для этих тестов не нужна.

## Сценарий Gherkin

```gherkin
Feature: Контракт внешнего сервиса уведомлений на fake

  Scenario: Успешный ответ по контракту
    Given fake-сервис поднят на случайном порту и настроен на принятие
    When адаптер отправляет уведомление через HttpClient с BaseAddress = fake
    Then операция успешна
    And fake записал один запрос с job_id, kind и Idempotency-Key

  Scenario: fake воспроизводит нарушение контракта
    Given fake настроен на статус 200 / без Content-Type / отказ в содержимом
    When адаптер отправляет уведомление
    Then возвращается предусмотренная контрактная ошибка
    And запросов к fake было ровно один
```

## Тесты

`tests/Oscar.Sla.Infrastructure.Tests/NotificationContractIntegrationTests.cs`
(реальный HTTP-стек, а не handler-stub):

- `Contract_Success_Over_Fake_Post_Succeeds` — успех и содержимое запроса на fake;
- `Escalation_Over_Fake_Ends_Escalated_With_No_Delivery_Error` — операция проекта
  целиком поверх fake;
- `Contract_Test_With_Wrong_Status_Over_Fake_Is_Status_Code_Error` — неверный статус;
- `Contract_Test_With_Missing_Content_Type_Over_Fake_Is_Header_Error` — нет заголовка;
- `Contract_Test_With_Declined_Content_Over_Fake_Is_Content_Error` — тело без приёма;
- `Transient_Slow_Response_Over_Fake_Is_Retried_And_Succeeds` — медленный ответ,
  повтор по таймауту, `Idempotency-Key` стабилен;
- `Contract_Refusal_Over_Fake_Is_Not_Retried` — отказ без повтора (ровно один запрос).
