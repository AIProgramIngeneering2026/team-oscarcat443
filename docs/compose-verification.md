# Практика 7.5: запуск из чистого клона

Проверка выполнялась в новом локальном клоне итоговой ветки: без `.env`,
готовых файлов сборки и личных токенов. Compose собрал образ API, загрузив
публичные пакеты NuGet, и запустил API с PostgreSQL 17.

```bash
git clone --origin source --no-local --branch feat/qwuipss-compose-incident-report "$PWD" /tmp/oscar-clean
cd /tmp/oscar-clean
test ! -e .env
bash scripts/start-demo.sh
docker compose ps
curl -i http://127.0.0.1:8080/health/ready
curl -i http://127.0.0.1:8080/health/live
# Создание синтетической Job — команда из раздела «Запуск API» в README.
docker compose down -v
```

Фактические результаты: оба контейнера получили статус `healthy`; readiness
вернул `200 {"status":"ready"}`, liveness — `200 {"status":"alive"}`.
Запрос к Job без токена вернул `401`, а создание с автоматически сгенерированным
токеном — `201`, состояние `OPEN` и заголовок `X-Correlation-ID`.
Скрипт создал игнорируемый Git файл `.env` с правами `0600`.
После `docker compose down -v` тестовые контейнеры, сеть и том удалены.
