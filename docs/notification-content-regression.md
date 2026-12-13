# Пункт 6.3. Содержимое и регрессия

Выбранный случай: провайдер возвращает допустимые HTTP-статус и заголовок, но тело
ответа содержит ошибочные данные — `{"accepted": false}` вместо подтверждения приёма.
Автотесты проверяют реакцию проекта: операция эскалации не выдаёт результат как успешный
без предупреждения, а сообщает пользователю ошибку доставки с кодом `notification_contract_content`.

## Gherkin

```gherkin
Feature: Доставка уведомления об эскалации

  Scenario: Провайдер отвечает по HTTP-контракту, но отказывает в содержимом
    Given планировщик эскалирует Job по причине "reaction_sla_breached"
    And провайдер уведомлений отвечает статусом 201 Created
    And заголовок Content-Type равен "application/json"
    But тело ответа {"accepted": false}
    When операция escalate возвращает результат
    Then результат операции успешен и Job переходит в ESCALATED
    And пользователь получает delivery_error с кодом notification_contract_content
    And эскалация остаётся сохранённой и не откатывается
```

Тесты: `tests/Oscar.Sla.Infrastructure.Tests/HttpNotificationAdapterTests.cs`
(`Send_WithValidStatusAndHeaders_ButDecliningContent_ReturnsContentContractError`,
`Send_WithValidStatusAndHeaders_ButMissingAcceptField_ReturnsContentContractError`,
`Escalation_WithValidStatusAndHeaders_ButDecliningContent_ReportsDeliveryError_AndKeepsEscalation`).

## Регрессия: тест красный без проверки, зелёный после исправления

Первая версия адаптера читала статус и заголовок, но не проверяла содержимое тела.
Прогон автотестов на этой версии (локально):

```
$ dotnet test tests/Oscar.Sla.Infrastructure.Tests --filter "FullyQualifiedName~HttpNotificationAdapterTests"
  Failed Send_WithValidStatusAndHeaders_ButDecliningContent_ReturnsContentContractError
  Error Message:
   Assert.False() Failure
  Expected: False
  Actual:   True
  Failed Escalation_WithValidStatusAndHeaders_ButDecliningContent_ReportsDeliveryError_AndKeepsEscalation
  Error Message:
   Assert.IsType() Failure: Value is null
  Expected: typeof(string)
  Actual:   null
Failed!  - Failed: 3, Passed: 0, Skipped: 0, Total: 3
```

Так выглядел дефект: тело `{"accepted": false}` с корректными статусом и заголовком
принималось как успех, `delivery_error` не заполнялся.

После добавления проверки `accepted: true` в `HttpNotificationAdapter` те же тесты зелёные:

```
$ dotnet test tests/Oscar.Sla.Infrastructure.Tests --filter "FullyQualifiedName~HttpNotificationAdapterTests"
Passed!  - Failed: 0, Passed: 3, Skipped: 0, Total: 3
```

Исправление — один метод `IsAccepted` в `src/Oscar.Sla.Infrastructure/HttpNotificationAdapter.cs`:
тело должно разбираться как объект JSON с полем `accepted: true`, иначе
`notification_contract_content`. Контракт описан в [notification-contract.md](notification-contract.md).
