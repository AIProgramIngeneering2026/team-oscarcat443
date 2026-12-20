# Практика 7.3–7.4: доступность и перенос PostgreSQL

## Правила проверок

- `GET /health/live` → `200 {"status":"alive"}`, если HTTP-процесс отвечает. Не проверяет БД, настройки доступа и провайдера уведомлений.
- `GET /health/ready` → `200 {"status":"ready"}` после применения миграций, инициализации списка исполнителей и успешного `SELECT 1` в PostgreSQL. При ошибке подключения, инициализации или превышении бюджета проверки (3 с) возвращает `503 {"status":"not_ready"}`. Проверка повторяется при каждом вызове; внешний провайдер не обязателен для приёма работы.
- Инициализация общая для запросов; таймаут пробы не прерывает миграции. Попытка инициализации ограничена 30 с и может быть повторена после ошибки.
- Оба маршрута не требуют токена и не раскрывают параметры подключения или текст исключения.

## Команда воспроизведения

```bash
bash scripts/verify-postgres.sh
```

Нужны полная локальная история Git, .NET SDK 10, Docker, Bash, `curl`, `jq` и
`openssl`. Скрипт запускает два отдельных PostgreSQL 17 и две версии API на
loopback, генерирует одноразовые учётные данные и удаляет временные ресурсы при
выходе. Если заняты порты, задайте `OLD_POSTGRES_PORT`, `NEW_POSTGRES_PORT`,
`OLD_API_PORT` и `NEW_API_PORT`.

Базовая версия `c153788` уже сохраняла Job в PostgreSQL через EF Core; поэтому
перенос выполняется не из SQLite, а из отдельной старой PostgreSQL в новую. Скрипт
создаёт синтетическую Job через `POST /jobs` старого API. Существенные команды
переноса и проверки (имена контейнеров и адреса назначает скрипт):

```bash
docker exec "$old_db" pg_dump -U oscar -d oscar --format=custom > demo.dump
docker exec -i "$new_db" pg_restore -U oscar -d oscar --exit-on-error --single-transaction < demo.dump
curl -i "$new_url/health/ready" # после инициализации; скрипт опрашивает до 30 раз
curl -i -H "$auth" "$new_url/jobs/$job_id"
docker exec "$new_db" psql -U oscar -d oscar -Atc 'SELECT "MigrationId" FROM "__EFMigrationsHistory" ORDER BY 1'
docker stop "$new_db"
curl -i "$new_url/health/ready"
curl -i "$new_url/health/live"
docker start "$new_db"
curl -i "$new_url/health/ready" # после запуска БД; скрипт опрашивает до 30 раз
```

Восстановление переносит данные и историю EF Core в пустую БД. Первый запрос
readiness применяет ещё не выполненную миграцию `JobCreationCorrelation`. У
старых Job поле происхождения остаётся `NULL`: ID исходного запроса не выдумывается.

## Фактический результат

```text
old POST /jobs -> HTTP 201, job_id=b2518388-816e-4394-947e-499afd93d6d9
ready: {"status":"ready"} HTTP 200
new GET /jobs/b2518388-816e-4394-947e-499afd93d6d9 -> HTTP 200
{"id":"b2518388-816e-4394-947e-499afd93d6d9","title":"Demo migration","state":"OPEN"}
20261129132940_InitialCreate
20261220152955_JobCreationCorrelation
API pid before PostgreSQL stop: 803203
ready: {"status":"not_ready"} HTTP 503
live: {"status":"alive"} HTTP 200
ready: {"status":"ready"} HTTP 200
API pid after PostgreSQL restart: 803203
```
