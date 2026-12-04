# Запуск Notification Service

Открой терминал в корне репозитория.

## Что реализовано

- API создания, просмотра и фильтрации уведомлений; пагинация.
- PostgreSQL / EF Core: уведомления, история попыток, Outbox и начальная миграция.
- Idempotency-Key: повтор не создаёт дубликат; другой payload с тем же ключом даёт 409.
- Отдельный Worker: RabbitMQ, SMTP, автоматические повторы и Dead Letter Queue.
- Ручной retry для Failed с сохранением истории предыдущих попыток.
- Структурированные JSON-логи, liveness и проверка готовности БД.
- Docker Compose для API, Worker, миграции, PostgreSQL, RabbitMQ и Mailpit.

Mailpit предоставляет локальный интерфейс для просмотра доставленных тестовых писем.

## Docker Compose

Запусти Docker в режиме Linux containers. Порты 5080, 5081, 5432, 5672, 1025, 8025 и 15672
должны быть свободны.

~~~powershell
docker compose up --build -d
docker compose ps -a
docker compose logs migrate
pwsh -NoProfile -File ./scripts/smoke-test.ps1
~~~

Сервис `migrate` должен завершиться с кодом 0. Для проверки скриптом нужен
PowerShell 7. GitHub Actions запускает полный сценарий в отдельном стеке:

~~~powershell
pwsh -NoProfile -File ./scripts/smoke-test.ps1 -ExerciseBrokerRecovery -ExerciseRetry
~~~

Первый флаг проверяет повторную доставку и пагинацию, удаляет пустую очередь доставки
и по очереди останавливает RabbitMQ и PostgreSQL. Второй
останавливает Mailpit, проверяет очередь ошибок и выполняет ручной повтор.
Для этих сценариев используй отдельный тестовый стек со стандартными настройками Compose.

## Ручная проверка API

~~~powershell
Invoke-RestMethod http://localhost:5080/health/ready

$body = @{
    recipient = "user@example.com"
    subject = "Первое уведомление"
    message = "Notification Service работает!"
    channel = "Email"
} | ConvertTo-Json

$key = [guid]::NewGuid().ToString()
$request = @{
    Method = "Post"
    Uri = "http://localhost:5080/api/notifications"
    Headers = @{ "Idempotency-Key" = $key }
    ContentType = "application/json; charset=utf-8"
    Body = [System.Text.Encoding]::UTF8.GetBytes($body)
}
$notification = Invoke-RestMethod @request
$notification
Invoke-RestMethod "http://localhost:5080/api/notifications/$($notification.id)"
Invoke-RestMethod "http://localhost:5080/api/notifications/$($notification.id)/attempts"
Invoke-RestMethod "http://localhost:5080/api/notifications?status=Sent&page=1&pageSize=20"
~~~

Начальный ответ: 202 Accepted. Через несколько секунд состояние должно стать Sent.
Письмо смотрите в Mailpit: http://localhost:8025. Mailpit перехватывает письма локально,
а не доставляет их в настоящий почтовый ящик.

RabbitMQ Management: http://localhost:15672, логин/пароль notifications / notifications.
Очередь доставки: notifications.delivery; окончательных ошибок: notifications.dead.
Пароли Compose предназначены только для разработки; порты привязаны к localhost.

Для нового сообщения создайте новый Idempotency-Key. Повтор с прежним ключом
и содержимым вернёт то же уведомление. Изменённый текст с прежним ключом даст 409.

## Проверка ошибок и повторов

Остановите Mailpit, создайте новое уведомление, дождитесь Failed:

~~~powershell
docker compose stop mailpit
~~~

Временные ошибки повторяются с задержками 5, 10 секунд, максимум 3 попытки за цикл.
SMTP timeout — 15 секунд, поэтому ожидайте до минуты и проверяйте историю.
Окончательная ошибка создаёт событие для DLQ. Затем:

~~~powershell
docker compose start mailpit
Invoke-RestMethod -Method Post "http://localhost:5080/api/notifications/$($notification.id)/retry"
~~~

Retry разрешён только из Failed. Общий AttemptsCount и история сохраняются,
AttemptsInCycle начинается заново.

Для проверки Outbox остановите RabbitMQ, создайте сообщение и запустите брокер:
API должен принять запрос, Worker — доставить его после восстановления соединения.

~~~powershell
docker compose stop rabbitmq
# Создайте новое уведомление с новым ключом.
docker compose start rabbitmq
docker compose logs --tail 100 worker
~~~

## Работа из VS Code

Можно запускать только инфраструктуру в Docker, а приложение — локально:

~~~powershell
docker compose up -d postgres rabbitmq mailpit
dotnet run --project src/NotificationService.Api -c Release -- --migrate
dotnet run --project src/NotificationService.Api -c Release
~~~

В другом терминале:

~~~powershell
dotnet run --project src/NotificationService.Worker -c Release
~~~

API: 5080, Worker health: 5081. Сначала примените миграцию.
Запросы REST Client: src/NotificationService.Api/NotificationService.Api.http.

## Проверки без Docker

~~~powershell
dotnet build Notification-Service.slnx -c Release
dotnet test Notification-Service.slnx -c Release --no-build
~~~

`/health` проверяет HTTP-процесс. `/health/ready` проверяет соединение с PostgreSQL,
а у Worker на порту 5081 дополнительно проверяет подписку RabbitMQ.
Доставку через RabbitMQ и SMTP проверяет сквозной сценарий.

## Остановка

~~~powershell
docker compose down
~~~

Именованные тома PostgreSQL и RabbitMQ сохраняются. Не используйте down -v,
если хотите сохранить уведомления и очередь.

## Ограничения надёжности

Outbox публикуется с publisher confirms; сообщение может быть опубликовано повторно.
Worker использует поколение задачи и PostgreSQL advisory lock, чтобы сериализовать
обработку одного уведомления и отбрасывать устаревшие задачи. Processing и начало
попытки сохраняются до SMTP, результат и следующий Outbox — одной транзакцией после SMTP.

При падении после передачи письма SMTP, но до сохранения Sent результат неизвестен:
повтор может доставить письмо ещё раз. Это at-least-once, а не exactly-once.
История отмечает прерванную попытку явно. Подтверждение SMTP означает приём письма
сервером, а не прочтение получателем.

Блокировки сессии требуют прямого подключения PostgreSQL (или session pooling);
transaction pooling PgBouncer для этого варианта не подходит.
