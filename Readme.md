# Notification Service

Asynchronous email delivery service built with C# and .NET 10. An HTTP API accepts notifications; a separate worker delivers them via SMTP. PostgreSQL stores state, attempt history and the transactional outbox; RabbitMQ transports delivery tasks.

## Quick start

With Docker running in Linux-container mode, run from the repository root:

```powershell
docker compose up --build -d
pwsh -NoProfile -File ./scripts/smoke-test.ps1
```

The smoke test creates a notification, verifies idempotent replay and conflicting payloads, waits for `Sent`, checks attempt history and verifies the email in [Mailpit](http://127.0.0.1:8025). See [manual API verification, retries and shutdown](GETTING-STARTED.md).

## Delivery architecture

```mermaid
flowchart LR
    Client -->|POST /api/notifications| API
    API -->|Notification + Outbox| DB[(PostgreSQL)]
    DB --> Dispatcher[Outbox dispatcher]
    Dispatcher -->|Publisher confirm| Queue[RabbitMQ]
    Queue --> Worker[Delivery consumer]
    Worker -->|SMTP| Mailpit
    Worker -->|State and history| DB
```

- The API returns `202 Accepted` after saving the notification and outbox event in one transaction. Clients receive an ID and can poll the status.
- Outbox events are published with RabbitMQ publisher confirmations. The worker uses a generation number and PostgreSQL locking to serialize processing for a notification and skip stale tasks.
- Transient failures are retried with a delay. Exhausted attempts transition to `Failed` and an error queue. Manual retry preserves previous attempt history.
- Unexpected worker failures (for example, an unavailable database) use a separate five-second delay queue. After three retries, the message enters the error queue as `ConsumerFailure`; notification state may remain unchanged. After recovery, an operator can route the original payload with the same generation back to `deliver`.
- A crash between SMTP acknowledgment and persisting `Sent` may produce duplicate email. `Sent` means acceptance by the SMTP server, not guaranteed inbox delivery.

## API

| Method | Path | Purpose |
| --- | --- | --- |
| POST | `/api/notifications` | Create with `Idempotency-Key` |
| GET | `/api/notifications` | List with filters and cursor pagination; pass `nextCursor` as `cursor` with the same filters |
| GET | `/api/notifications/{id}` | Current status and details |
| GET | `/api/notifications/{id}/attempts` | Attempt history |
| POST | `/api/notifications/{id}/retry` | Retry a failed delivery |
| GET | `/health`, `/health/ready` | API checks database; worker checks database and broker subscription |

## Tests

```powershell
dotnet test Notification-Service.slnx -c Release
```

GitHub Actions builds the solution, runs tests and checks Docker Compose with Mailpit. The full recovery and retry scenario uses a separate test stack:

```powershell
pwsh -NoProfile -File ./scripts/smoke-test.ps1 -ExerciseBrokerRecovery -ExerciseRetry
```

It covers HTTP and broker message replay, pagination during inserts, subscription and outbox recovery, bounded retries during database outages and manual delivery after SMTP failure.

Compose binds ports to localhost. This is a local development service with test data; external deployment requires API authorization and production credentials.

Further reading: [notification model](docs/02-notification-model.md) · [delivery pipeline](docs/03-delivery-pipeline.md).
