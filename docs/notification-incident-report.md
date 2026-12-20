# Практика 7.6: провайдер не ответил вовремя

## Как воспроизвести

Нужны .NET SDK 10 и Docker для тестового PostgreSQL. Из корня репозитория:

```bash
dotnet test tests/Oscar.Sla.Api.Tests --filter FullyQualifiedName~NotificationIncidentReportTests --logger 'console;verbosity=detailed'
```

1. Тест запускает fake из практики 6 и настраивает задержку ответа 12 секунд
   (больше таймаута попытки и общего бюджета ожидания). Реальный провайдер не нужен.
2. Создаёт синтетическую Job и отправляет `POST /jobs/{id}/operations` с
   операцией `escalate` и причиной `reaction_sla_breached`.
3. Берёт `X-Correlation-ID` ответа, отбирает записи этого запроса и этого
   `job_id`, отдельно читает Job и проверяет её сохранённую историю.

Фрагмент фактических событий одного запроса (тест печатает безопасную проекцию
структурированных полей):

```jsonl
{"timestamp":"2026-12-20T15:35:32.6853346+00:00","level":"Information","correlation_id":"55384254f34b4fc68b223ee11ee8fb83","job_id":"21851c90-bc47-4132-8bba-dd4324c74fe4","operation":"escalate","outcome":"started","error_code":null}
{"timestamp":"2026-12-20T15:35:32.7460909+00:00","level":"Information","correlation_id":"55384254f34b4fc68b223ee11ee8fb83","job_id":"21851c90-bc47-4132-8bba-dd4324c74fe4","operation":"deliver_notification","outcome":"started","error_code":null}
{"timestamp":"2026-12-20T15:35:37.7489582+00:00","level":"Warning","correlation_id":"55384254f34b4fc68b223ee11ee8fb83","job_id":"21851c90-bc47-4132-8bba-dd4324c74fe4","operation":"deliver_notification","outcome":"failed","error_code":"notification_delivery_failed"}
{"timestamp":"2026-12-20T15:35:37.762935+00:00","level":"Information","correlation_id":"55384254f34b4fc68b223ee11ee8fb83","job_id":"21851c90-bc47-4132-8bba-dd4324c74fe4","operation":"escalate","outcome":"succeeded","error_code":null}
```

## Что подтверждено и чего мы не знаем

- **Журнал:** приложение не подтвердило доставку уведомления, но завершило
  эскалацию успешно. События относятся к одной Job и одному запросу.
- **Отдельные проверки:** ответ эскалации — HTTP 200; последующее чтение вернуло
  `ESCALATED`, в БД записано `notification_failed`, а счётчик fake в этом
  прогоне показал три полученных HTTP-вызова. Задержка известна из настройки fake,
  а не из общего кода `notification_delivery_failed`.
- **По журналу не установить:** был ли причиной таймаут, разрыв соединения или
  ошибка контракта; сколько было попыток и дошёл ли побочный эффект до получателя.
  Даже таймаут не доказывает, что провайдер не принял работу.
- **Гипотеза для реального инцидента:** провайдер принял запрос, но ответил позже
  бюджета клиента. Для проверки нужны тайминги на стороне провайдера и запись
  приёма/доставки по его ключу дедупликации, сопоставленные с интервалом события.
  Сами ключи, содержимое запросов и токены в журнал приложения не выводятся.
