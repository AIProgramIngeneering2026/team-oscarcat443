# Oscar SLA Monitoring

**Команда:** oscarcat443  
**Тип проекта:** сервис регистрации и обработки IT-инцидентов с контролем SLA.

## P8 operator advice

Use Git, Bash, Docker with Compose, openssl, curl and jq.
In a clean clone the script generates local tokens and starts the API with
PostgreSQL. Delivery is disabled by default, so escalation records a delivery
failure. The built-in mock suggests checking delivery without calling external APIs.

```bash
git clone https://github.com/AIProgramIngeneering2026/team-oscarcat443.git
cd team-oscarcat443
bash scripts/start-demo.sh
source .env
api="http://127.0.0.1:$API_PORT"
auth="Authorization: Bearer $OPERATOR_TOKEN"
post() {
  curl -fsS -H "$auth" -H 'Content-Type: application/json' -d "$2" "$api/$1"
}
id=$(curl -fsS -H "$auth" -H "Idempotency-Key: $(openssl rand -hex 16)" \
  -H 'Content-Type: application/json' -d '{"title":"Network","category":"network","description":"Demo","priority":"high"}' \
  "$api/jobs" | jq -er .id)
post "jobs/$id/operations" '{"operation":"escalate","params":{"reason":"reaction_sla_breached"}}'
post "jobs/$id/operations" '{"operation":"transition","params":{"to":"CANCELLED"}}'
path="jobs/$id/advice"
proposal=$(curl -fsS -X POST -H "$auth" "$api/$path")
echo "$proposal" | jq .
pid=$(echo "$proposal" | jq -er .proposal_id)
post "$path/$pid/decision" '{"choice":"accept","comment":"Check provider log"}' | jq .
docker compose restart api
docker compose up -d --wait
curl -fsS -H "$auth" "$api/$path" | jq .
curl -fsS -H "$auth" "$api/jobs/$id" | jq .state
docker compose logs api | grep "$id"
docker compose down
```

Expect pending and decision=null before submitting the decision. After restart,
check for decided, the original timestamp and the unchanged CANCELLED state.
Accepting advice never sends a notification. See the [contract and upgrade
check](docs/advice.md) to run with local PostgreSQL without Docker.

Tests require .NET SDK 10 and either Docker or OSCAR_TEST_POSTGRES pointing to
a test database with permission to create schemas. The first command runs
the [CI regression suite](.github/workflows/tests.yml). The second shows
the log entries for a fabricated fact, successful analysis and operator decision.

```bash
dotnet test Oscar.Sla.slnx --configuration Release
dotnet test tests/Oscar.Sla.Api.Tests --filter FullyQualifiedName~AdviceJournalTests --logger 'console;verbosity=detailed'
```

## Какую проблему решает сервис

Oscar SLA Monitoring помогает IT-поддержке регистрировать инциденты, назначать ответственных, отслеживать сроки реакции и устранения проблем, а также своевременно эскалировать просроченные обращения. Сервис сохраняет историю обработки, чтобы команда могла восстановить ход работы и понять, где возникла задержка.

## Для кого предназначен

- **Инициатор (Reporter)** — сообщает о проблеме и отслеживает её статус.
- **Диспетчер (Dispatcher)** — распределяет инциденты между исполнителями.
- **Исполнитель (Assignee)** — устраняет проблему и фиксирует результат.
- **Руководитель (Manager)** — контролирует SLA и обрабатывает эскалации.

## Что входит в систему

- регистрация инцидентов с категорией, приоритетом и описанием;
- назначение и переназначение исполнителей;
- управление жизненным циклом инцидента с проверкой допустимых переходов;
- расчёт и контроль сроков реакции и решения по SLA;
- эскалация просроченных инцидентов;
- фиксация решения, подтверждение и закрытие;
- история изменений и действий;
- отправка уведомлений через внешний HTTP-сервис.

## Что не входит в систему

- полноценный пользовательский интерфейс;
- облачный деплой и эксплуатация production-инфраструктуры;
- реальные платежи и обработка чувствительных персональных данных;
- автоматическое исправление инфраструктурных неисправностей;
- полноценная замена существующих ITSM/CMDB-платформ;
- самостоятельное принятие решений языковой моделью в первой версии.

## Инженерная архитектура

Основной поток обработки строится по схеме:

`Request → Job → Dispatcher → Registry → Tool → ToolResult`

- **Request** — запрос на создание или изменение инцидента.
- **Job** — инцидент как единица работы с идентификатором, состоянием, сроками SLA и историей.
- **Dispatcher** — выбирает исполнителя операции, не зная конкретных реализаций инструментов.
- **Registry** — хранит доступные инструменты и предоставляет их по имени операции.
- **Tool** — отдельный исполнитель, например маршрутизация или эскалация.
- **ToolResult** — единый результат выполнения инструмента, включая информацию об ошибке.

Планируемые инструменты: `RoutingTool` для назначения исполнителя и `EscalationTool` для обработки нарушения SLA. Уведомления отправляются через отдельный HTTP-адаптер с timeout и ограниченным retry. Для тестирования сетевого взаимодействия будет использоваться fake-сервис.

## Жизненный цикл инцидента

Основные состояния: `OPEN`, `IN_PROGRESS`, `ESCALATED`, `RESOLVED`, `CLOSED`, `CANCELLED`. Разрешённые переходы и условия их выполнения описаны в [требованиях](docs/requirements.md). Недопустимый переход не должен менять состояние инцидента.

## Перспектива второго семестра

В архитектуре предусмотрен отдельный шов для LLM. Во втором семестре модель можно подключить для классификации текста инцидента, предложения приоритета и подходящего исполнителя. В первой версии маршрутизация и контроль SLA выполняются детерминированной логикой; LLM не является обязательной зависимостью основного процесса.

## Документация

- [Требования и пользовательские сценарии](docs/requirements.md)
- [Правила разработки и Definition of Done](CONTRIBUTING.md)

## Доменное ядро и тесты

Доменное ядро (`src/Oscar.Sla.Core`) не зависит от веб-фреймворка и БД. Первый компонент — `Job` с проверкой
переходов по [диаграмме состояний](docs/job-states.md): недопустимый переход отклоняется явной ошибкой
`invalid_transition` и не меняет состояние.

Запуск всех тестов одной командой:

```
dotnet test Oscar.Sla.slnx
```

## Хранилище прототипа

`Oscar.Sla.Infrastructure` реализует интерфейсы ядра через PostgreSQL. Схема находится
в модели EF Core `IncidentDbContext`; сгенерированные миграции находятся
в `src/Oscar.Sla.Infrastructure/Migrations`, версии — в `__EFMigrationsHistory`.
`PostgresJobDatabase.Migrate()` применяет только новые миграции. `IJobSession`
сохраняет Job, результат и историю одной транзакцией; без `Commit()` изменения
откатываются. Тесты хранилища входят в общую команду `dotnet test Oscar.Sla.slnx`.
Транзакции и демонстрационная SLA-политика: [ADR 0003](docs/adr/0003-postgres-transactions.md).

Для интеграционных тестов нужен Docker: Testcontainers сам запускает PostgreSQL 17
и удаляет тестовые контейнеры. Альтернатива — переменная `OSCAR_TEST_POSTGRES`
со строкой подключения к отдельной тестовой БД, где разрешено создание схем.
Каждый тест создаёт и удаляет только свою случайно именованную схему.

Тесты следуют Arrange–Act–Assert: сначала подготовка, затем действие и чтение
результата, в конце только проверки. Классы тестов выполняются параллельно
(до четырёх на сборку), методы одного класса последовательно — стандарт xUnit.
Общей сериализующей PostgreSQL-коллекции нет; классы имеют отдельные fixtures,
а каждый тест — изолированную схему. Настройки: `tests/xunit.runner.json`.

Создание новой миграции (после изменения модели, не редактированием SQL):

```bash
dotnet tool restore
dotnet ef migrations add ChangeName --project src/Oscar.Sla.Infrastructure
dotnet ef database update --project src/Oscar.Sla.Infrastructure
```

Строка подключения задаётся через `ConnectionStrings__Postgres`.
Текущая InitialCreate рассчитана на пустую БД. Старые экспериментальные таблицы
ручного SQL-прототипа автоматически не удаляются и не конвертируются: для них
потребуется отдельный согласованный перенос данных либо новая БД.

Для запуска только БД задайте `POSTGRES_PASSWORD` и выполните
`docker compose up -d --wait postgres`. Данные сохраняются в Docker volume.
Команды и результаты переноса синтетической Job: [проверка PostgreSQL](docs/postgres-verification.md).

## Команда

Прикладные сценарии и гарантии идемпотентности описаны в [docs/application.md](docs/application.md).

**oscarcat443:** `qwuipss`, `Serega372`, `seaz96`.

## Запуск API

Нужны Docker с Compose, Bash и `openssl`. Из чистого клона:

```bash
bash scripts/start-demo.sh
curl -i http://127.0.0.1:8080/health/ready
curl -i http://127.0.0.1:8080/health/live
```

Скрипт копирует настройки из `.env.example`, создаёт пароль PostgreSQL и два
локальных токена в игнорируемом `.env`, затем собирает API и запускает оба
контейнера. Повторный запуск сохраняет этот файл и данные. Личные токены не нужны.
Пример создания Job из Bash с автоматически созданным токеном:

```bash
source .env
curl -i "http://127.0.0.1:$API_PORT/jobs" \
  -H "Authorization: Bearer $REPORTER_TOKEN" -H "Idempotency-Key: demo-$(openssl rand -hex 8)" \
  -H 'Content-Type: application/json' \
  -d '{"title":"Demo","description":"Synthetic incident","category":"network","priority":"high"}'
docker compose down
```

Для удаления и контейнеров, и демонстрационной БД используйте `docker compose down -v`.
Reporter создаёт и читает Job, Operator также выполняет операции. Токены должны
различаться и иметь не менее 24 символов. Health-маршруты доступны без токена.
Readiness проверяет PostgreSQL и миграции, liveness — только HTTP-процесс.
Результаты остановки и восстановления БД: [проверка PostgreSQL](docs/postgres-verification.md).
Результаты запуска из чистого клона: [проверка Compose](docs/compose-verification.md).

Ответы несут серверный `X-Correlation-ID`, в JSON-журнале API рабочие события
можно связать по `job_id` и `correlation_id`. Фоновая проверка SLA выполняется
раз в 60 секунд (настройка `Sla__PollSeconds`) и записывает также
`creation_correlation_id`, если он есть у Job.
[Воспроизведение отказа и разбор журнала](docs/notification-incident-report.md).

OpenAPI строится из endpoint-метаданных ASP.NET Core, а не редактируется вручную:

- runtime: `GET /openapi/v1.json`;
- артефакт сборки: `docs/api/openapi.json`;
- обновление артефакта: `dotnet build src/Oscar.Sla.Api`.

Контрактные тесты получают runtime-документ, валидируют ответы по его схемам и
сравнивают его с артефактом сборки.

## Полная проверка

```bash
dotnet test Oscar.Sla.slnx
```

Для запуска тестов нужен .NET SDK 10. Команда запускает модульные,
PostgreSQL-интеграционные и API-контрактные тесты.
Testcontainers поднимает PostgreSQL 17. Если на машине неполный ASP.NET targeting
pack и SDK сообщает `NETSDK1226`, временная команда:

```bash
dotnet test Oscar.Sla.slnx -p:AllowMissingPrunePackageData=true
```

- [Сценарии и ограничения доставки](docs/application.md)

## Уведомления через внешний HTTP-сервис

Эскалация отправляет уведомление во внешний сервис через `HttpNotificationAdapter`
(контракт — [docs/notification-contract.md](docs/notification-contract.md)). Доставка
ограничена таймаутом попытки, общем пределом ожидания и ограниченными повторами
([docs/notification-retries.md](docs/notification-retries.md)); повтор безопасен,
так как сервис дедуплицирует по `Idempotency-Key`.

Контрактные тесты обращаются к управляемому fake-сервису
([docs/notification-fake.md](docs/notification-fake.md)), который поднимается в
процессе теста на случайном порту, и не требуют учётных данных провайдера. Запуск
этих тестов одной командой из чистого клона (Docker не нужен):

```bash
dotnet test tests/Oscar.Sla.Infrastructure.Tests --filter "FullyQualifiedName~NotificationContractIntegrationTests"
```

Тот же набор входит в полный прогон `dotnet test Oscar.Sla.slnx`, который
выполняется в CI (задание `Tests and coverage`).

## Покрытие и CI

Для измерения покрытия ядра используйте PowerShell из корня репозитория:

```powershell
./scripts/test-coverage.ps1
```

Скрипт запускает модульные тесты с Coverlet, сохраняет `coverage.cobertura.xml` в `TestResults/coverage/`
и возвращает ошибку, если покрытие `Oscar.Sla.Core` ниже 85% строк или 70% ветвей.
Полный набор и этот порог проверяет GitHub Actions в задании `Tests and coverage`.
Результат покрытия можно скачать из запуска как `core-coverage`.

В настройках командного репозитория администратор делает `Tests and coverage`
обязательной проверкой для `main` (`Settings → Branches` или `Settings → Rules → Rulesets`).
Проверка появится в списке после первого запуска workflow на PR.

- [Стратегия тестирования](docs/testing.md)
