# Запуск Notification Service

Рабочая папка: C:\Users\MOHAPX\Notification-Service.

## Что реализовано

- API создания, просмотра и фильтрации уведомлений; пагинация.
- PostgreSQL / EF Core: уведомления, история попыток, Outbox и начальная миграция.
- Idempotency-Key: повтор не создаёт дубликат; другой payload с тем же ключом даёт 409.
- Отдельный Worker: RabbitMQ, SMTP, автоматические повторы и Dead Letter Queue.
- Ручной retry для Failed с сохранением истории предыдущих попыток.
- Структурированные JSON-логи, liveness и проверка готовности БД.
- Docker Compose для API, Worker, миграции, PostgreSQL, RabbitMQ и Mailpit.

Это backend: веб-интерфейса пользователя пока нет. Redis, Swagger UI, авторизация
и дополнительные каналы доставки ещё не реализованы.

## Текущая проверка

Сборка и тесты, не требующие серверов, выполняются локально. Docker пока не установлен:
полный сценарий PostgreSQL → RabbitMQ → Worker → Mailpit ещё не проверен.
Не выдаём успешную компиляцию за подтверждение работы всей инфраструктуры.

## Когда установите Docker

Установку и загрузку образов выполняете вы. После запуска Docker Desktop
(режим Linux containers) откройте терминал в корне проекта.
Остановите прежний API через Ctrl+C, чтобы освободить порт 5080, затем:

~~~powershell
docker compose up --build -d
docker compose ps -a
docker compose logs migrate
~~~

Первая команда скачает образы и зависимости сборки. Сервис migrate должен завершиться
с кодом 0, API и Worker — продолжать работу.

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
& "C:\Program Files\dotnet\dotnet.exe" run --project src/NotificationService.Api -c Release -- --migrate
& "C:\Program Files\dotnet\dotnet.exe" run --project src/NotificationService.Api -c Release
~~~

В другом терминале:

~~~powershell
& "C:\Program Files\dotnet\dotnet.exe" run --project src/NotificationService.Worker -c Release
~~~

API: 5080, Worker health: 5081. Сначала примените миграцию.
Запросы REST Client: src/NotificationService.Api/NotificationService.Api.http.

## Проверки без Docker

~~~powershell
& "C:\Program Files\dotnet\dotnet.exe" build Notification-Service.slnx --no-restore -c Release
& "C:\Program Files\dotnet\dotnet.exe" test Notification-Service.slnx --no-restore -c Release
~~~

Пакеты уже восстановлены пользователем. При изменении зависимостей restore выполняется
отдельно пользователем. API без PostgreSQL отвечает на /health, но /health/ready
и операции хранения недоступны. Это ожидаемо.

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

Следующие задачи: интеграционные тесты на реальных контейнерах, Redis rate limiting,
авторизация перед внешним доступом, метрики и политика очистки истории/Outbox.
