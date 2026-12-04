# Notification Service

Асинхронный сервис доставки email на C# и .NET 10. HTTP API принимает уведомление, а отдельный Worker доставляет его через SMTP. PostgreSQL хранит состояние, историю попыток и Outbox, RabbitMQ передаёт задачи Worker.

## Запуск и проверка

В корне проекта, при запущенном Docker с поддержкой Linux-контейнеров:

```powershell
docker compose up --build -d
pwsh -NoProfile -File ./scripts/smoke-test.ps1
```

Скрипт создаёт тестовое уведомление, проверяет повтор с тем же `Idempotency-Key` и конфликт с другим содержимым, ждёт `Sent`, сверяет историю и проверяет письмо в Mailpit. Почту можно открыть в [Mailpit](http://127.0.0.1:8025). [Ручная проверка API, повторы и остановка](GETTING-STARTED.md).

## Как работает доставка

```mermaid
flowchart LR
    Client -->|POST /api/notifications| API
    API -->|Notification + Outbox| DB[(PostgreSQL)]
    DB --> Dispatcher[Outbox dispatcher]
    Dispatcher -->|Publisher confirm| Queue[RabbitMQ]
    Queue --> Worker[Delivery consumer]
    Worker -->|SMTP| Mailpit
    Worker -->|Статус и история| DB
```

- API отвечает `202 Accepted` после сохранения уведомления и события в одной транзакции. Клиент может сразу получить ID и опрашивать статус.
- Outbox публикуется с подтверждением RabbitMQ. Worker использует номер поколения и блокировку PostgreSQL, чтобы сериализовать обработку одного уведомления и пропускать устаревшие задачи.
- Временные ошибки повторяются с задержкой. После исчерпания попыток статус становится `Failed`, а событие попадает в очередь ошибок. Ручной повтор сохраняет историю предыдущих попыток.
- Неожиданные ошибки Worker, например недоступность PostgreSQL, используют отдельную очередь с задержкой в пять секунд. После трёх повторов сообщение попадает в очередь ошибок как `ConsumerFailure`. Если БД недоступна, состояние уведомления может остаться прежним. После устранения причины оператор может вернуть исходный payload с тем же поколением в маршрут `deliver` для обработки.
- При обрыве между подтверждением SMTP и записью `Sent` возможна повторная отправка письма. Статус `Sent` означает приём SMTP-сервером.

## API

| Метод | Путь | Назначение |
| --- | --- | --- |
| `POST` | `/api/notifications` | Создать уведомление с `Idempotency-Key` |
| `GET` | `/api/notifications` | Список с фильтрами и пагинацией. Для продолжения передай `nextCursor` как `cursor` с теми же фильтрами |
| `GET` | `/api/notifications/{id}` | Текущий статус и сведения об уведомлении |
| `GET` | `/api/notifications/{id}/attempts` | История попыток |
| `POST` | `/api/notifications/{id}/retry` | Повторить доставку из состояния `Failed` |
| `GET` | `/health` и `/health/ready` | API проверяет БД, Worker проверяет БД и подписку RabbitMQ |

## Тесты

```powershell
dotnet test Notification-Service.slnx -c Release
```

GitHub Actions собирает решение, запускает тесты и отдельно проверяет Docker Compose с Mailpit. Полный сценарий в отдельном тестовом стеке:

```powershell
pwsh -NoProfile -File ./scripts/smoke-test.ps1 -ExerciseBrokerRecovery -ExerciseRetry
```

Сценарий проверяет повтор HTTP-запроса и сообщения RabbitMQ, пагинацию при вставке, восстановление подписки и Outbox, ограничение повторов при отказе БД и ручную доставку после отказа SMTP.

Compose публикует порты только на localhost. API предназначен для локальной разработки с тестовыми данными. Для развёртывания с внешним доступом потребуется авторизация API и настройка рабочих учётных данных.

Подробнее: [модель уведомления](docs/02-notification-model.md) · [конвейер доставки](docs/03-delivery-pipeline.md).
