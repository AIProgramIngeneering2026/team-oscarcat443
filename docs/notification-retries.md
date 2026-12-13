# Пункт 6.5. Ограниченные повторы

Доставка уведомления — операция с побочным эффектом: `POST /notifications` создаёт
уведомление во внешнем сервисе. Повтор допустим, только пока внешний сервис
поддерживает защиту от дубликатов: каждый запрос несёт стабильный
`Idempotency-Key` (детали в [notification-contract.md](notification-contract.md)),
по которому провайдер распознаёт повторную доставку того же уведомления.

Реализация — `HttpNotificationAdapter` в `src/Oscar.Sla.Infrastructure`
(см. `SendCore`/`AttemptAsync`).

## Причины повтора

| Причина | Повторяемо? | Код ошибки при исчерпании |
|---|---|---|
| Транспортная ошибка: сервис недоступен, соединение сброшено (`HttpRequestException`) | Да — временный сбой | `notification_transport_failed` |
| Ответ не пришёл за таймаут попытки (`HttpClient.Timeout`) | Да — запрос мог быть обработан, dedup по `Idempotency-Key` спасает от дубликата | `notification_transport_failed` |
| Статус не `201` (включая `4xx`/`5xx`) — опредёлённый отказ по контракту | Нет | `notification_contract_status_code` |
| Отсутствует или неверный `Content-Type` | Нет | `notification_contract_header` |
| Тело не подтверждает приём (`accepted: true`) | Нет | `notification_contract_content` |

Повтор выполняется только для временных сбоев. Определённый отказ (контрактное
нарушение) не повторяется: повтор был бы бесполезен и мог продублировать обработку.

## Предел повторов с учётом общего времени

- **Предел попыток** — `MaxAttempts` (`HttpNotificationAdapter.DefaultMaxAttempts = 3`),
  включает первую попытку и два повтора.
- **Задержка между повторами** — `RetryDelay`, по умолчанию 100 мс, настраивается
  в конструкторе (в тестах выставляется в ноль для быстроты).
- **Общее время** — все попытки выполняются под одним общим пределом
  `OperationLimit` (по умолчанию 5 с), как и в пункте 6.4. Если общий предел
  иссяк во время повторов, операция завершается по `notification_transport_failed`
  с сообщением `overall wait limit`. Таким образом повтор не может растянуть
  операцию дольше предела ожидания, независимо от числа попыток.
- При исчерпании попыток ошибка сообщает об этом: `notification delivery failed
  after N attempts; last error: <code>: <message>`.

## Сценарий Gherkin

```gherkin
Feature: Ограниченные повторы доставки уведомления

  Scenario: Временный сбой, после которого разрешённый повтор успешен
    Given адаптер настроен на контролируемый fake с маленьким таймаутом попытки
    And первая попытка обрывается по таймауту (временный сбой)
    When операция escalate сохраняет эскалацию и вызывает адаптер уведомлений
    Then запасная попытка выполняется с тем же Idempotency-Key
    And доставка завершается успешно, delivery_error отсутствует

  Scenario: Определённый отказ — повтор не выполняется
    Given fake отвечает статусом 400 и отклоняет содержимое
    When адаптер отправляет уведомление
    Then возвращается ошибка notification_contract_status_code
    And запрос к сервису был ровно один

  Scenario: Предел повторов с учётом общего времени
    Given сервис недоступен постоянно и таймаут попытки мал
    When адаптер отправляет уведомление
    Then происходит не более MaxAttempts попыток
    And вся операция завершается не позже OperationLimit
```

## Тесты

`tests/Oscar.Sla.Infrastructure.Tests/NotificationRetryTests.cs`:

- `Send_Retries_After_Transient_Transport_Failure_And_Succeeds` — временный
  транспортный сбой, повтор успешен, `Idempotency-Key` стабилен между попытками;
- `Send_Retries_After_Per_Attempt_Timeout_And_Succeeds` — повтор по таймауту
  попытки;
- `Send_Does_Not_Retry_On_Definitive_Content_Refusal` и
  `Send_Does_Not_Retry_On_Status_Refusal` — отказ без повтора (ровно один запрос);
- `Send_Missing_Content_Type_Is_Definitive_And_Not_Retried` — нарушение заголовка
  без повтора;
- `Send_Stops_After_MaxAttempts_On_Persistent_Transport_Failure` — предел
  попыток и сообщение `after 3 attempts`;
- `Retries_Stay_Under_The_Overall_Operation_Limit` — ретраи завершаются по общему
  пределу ожидания;
- `Escalation_Recovers_After_Transient_Retry_With_No_Delivery_Error` — операция
  проекта после повтора успешна, без `delivery_error`.
