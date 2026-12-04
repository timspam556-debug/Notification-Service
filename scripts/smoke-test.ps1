#requires -Version 7.0
[CmdletBinding()]
param(
    [uri] $ApiBaseUri = 'http://127.0.0.1:5080',
    [uri] $WorkerBaseUri = 'http://127.0.0.1:5081',
    [uri] $MailpitBaseUri = 'http://127.0.0.1:8025',
    [uri] $RabbitManagementBaseUri = 'http://127.0.0.1:15672',
    [ValidateRange(1, 600)]
    [int] $TimeoutSeconds = 90,
    [switch] $ExerciseRetry,
    [switch] $ExerciseBrokerRecovery
)

$ErrorActionPreference = 'Stop'
$api = $ApiBaseUri.AbsoluteUri.TrimEnd('/')
$worker = $WorkerBaseUri.AbsoluteUri.TrimEnd('/')
$mailpit = $MailpitBaseUri.AbsoluteUri.TrimEnd('/')
$rabbit = $RabbitManagementBaseUri.AbsoluteUri.TrimEnd('/')
$rabbitToken = [Convert]::ToBase64String([Text.Encoding]::ASCII.GetBytes('notifications:notifications'))

function Wait-Until($description, [scriptblock] $condition) {
    $timer = [Diagnostics.Stopwatch]::StartNew()
    do {
        $result = & $condition
        if ($result) { return $result }
        Start-Sleep -Milliseconds 500
    } while ($timer.Elapsed.TotalSeconds -lt $TimeoutSeconds)
    throw "Timed out waiting for $description."
}

function New-SmokePayload($label) {
    $token = [guid]::NewGuid().ToString('N')
    return @{
        recipient = "smoke-$token@example.test"
        subject = "Notification smoke test $label $token"
        message = "Delivery check $token"
        channel = 'Email'
    }
}

function Submit-Notification($payload, $key, $expectedStatus = 202) {
    $result = Invoke-RestMethod -Uri "$api/api/notifications" -Method Post `
        -Headers @{ 'Idempotency-Key' = $key } -ContentType 'application/json' `
        -Body ($payload | ConvertTo-Json -Compress) -SkipHttpErrorCheck -StatusCodeVariable status -TimeoutSec 5
    if ($status -ne $expectedStatus) {
        throw "POST /api/notifications returned $status, expected $expectedStatus."
    }
    return $result
}

function Wait-ForStatus($id, $expectedStatus) {
    Wait-Until "notification $id to reach $expectedStatus" {
        $item = Invoke-RestMethod "$api/api/notifications/$id" -TimeoutSec 5
        if ($item.status -eq $expectedStatus) { return $item }
        if ($item.status -in @('Sent', 'Failed')) {
            throw "Notification $id reached $($item.status) instead of ${expectedStatus}: $($item.lastError)"
        }
    }
}

function Assert-Mail($payload) {
    $query = [uri]::EscapeDataString("to:$($payload.recipient)")
    $inbox = Wait-Until "mail for $($payload.recipient)" {
        $result = Invoke-RestMethod "$mailpit/api/v1/search?query=$query" -TimeoutSec 5 `
            -SkipHttpErrorCheck -StatusCodeVariable status
        if ($status -eq 200 -and $result.messages.Count -gt 0) { return $result }
    }
    if ($inbox.messages.Count -ne 1 -or $inbox.messages[0].Subject -ne $payload.subject) {
        throw 'Mailpit did not capture exactly one message with the expected subject.'
    }
    $item = Invoke-RestMethod "$mailpit/api/v1/message/$($inbox.messages[0].ID)" -TimeoutSec 5
    if ($item.Text.Trim() -ne $payload.message) {
        throw 'The captured email body does not match the request.'
    }
}

function Invoke-Compose($action, $service) {
    docker compose --file (Join-Path $PSScriptRoot '../compose.yaml') $action $service
    if ($LASTEXITCODE -ne 0) { throw "docker compose $action $service failed ($LASTEXITCODE)." }
}

function Invoke-RabbitManagement($path, $method = 'Get', $body = $null) {
    $request = @{
        Uri = "$rabbit/api/$path"
        Method = $method
        Headers = @{ Authorization = "Basic $rabbitToken" }
        TimeoutSec = 5
    }
    if ($null -ne $body) {
        $request.ContentType = 'application/json'
        $request.Body = $body | ConvertTo-Json -Compress
    }
    Invoke-RestMethod @request
}

function Assert-DeadLetter($notificationId, $type = 'DeadLetter') {
    Wait-Until "$type event for $notificationId" {
        $messages = Invoke-RabbitManagement 'queues/%2F/notifications.dead/get' 'Post' @{
            count = 100
            ackmode = 'ack_requeue_true'
            encoding = 'auto'
            truncate = 50000
        }
        foreach ($message in $messages) {
            if ($message.properties.type -eq $type) {
                $event = $message.payload | ConvertFrom-Json
                if ($event.notificationId -eq $notificationId) { return $message }
            }
        }
    }
}

function Publish-TestDelivery($notificationId) {
    $result = Invoke-RabbitManagement 'exchanges/%2F/notifications.exchange/publish' 'Post' @{
        properties = @{ content_type = 'application/json'; delivery_mode = 2; type = 'Deliver' }
        routing_key = 'deliver'
        payload = @{ NotificationId = $notificationId; Generation = 1 } | ConvertTo-Json -Compress
        payload_encoding = 'string'
    }
    if (-not $result.routed) { throw "Probe delivery for $notificationId was not routed." }
}

function Wait-ForReadiness($serviceUrl, $expectedStatus) {
    $null = Wait-Until "$serviceUrl readiness to return $expectedStatus" {
        try {
            $response = Invoke-WebRequest "$serviceUrl/health/ready" -TimeoutSec 5 -SkipHttpErrorCheck
            if ($response.StatusCode -eq $expectedStatus) { return $true }
        } catch [System.Net.Http.HttpRequestException], [System.Threading.Tasks.TaskCanceledException] {
            # The service may still be starting.
        }
    }
}

Wait-ForReadiness $api 200
$payload = New-SmokePayload 'delivery'
$key = [guid]::NewGuid().ToString()
$first = Submit-Notification $payload $key
$replay = Submit-Notification $payload $key
if (-not $first.id -or $first.id -ne $replay.id) { throw 'Idempotent replay returned a different notification.' }
$differentPayload = $payload.Clone()
$differentPayload.subject = 'Different subject'
$null = Submit-Notification $differentPayload $key 409
$sent = Wait-ForStatus $first.id 'Sent'
$history = Invoke-RestMethod "$api/api/notifications/$($sent.id)/attempts" -TimeoutSec 5
if ($history.total -ne 1 -or $history.items[0].status -ne 'Sent') {
    throw 'Expected one successful attempt for the initial delivery.'
}
Assert-Mail $payload
Write-Host "Delivery, captured email and idempotent replay verified for $($first.id)."

if ($ExerciseBrokerRecovery) {
    Wait-ForReadiness $worker 200
    Publish-TestDelivery $first.id
    $null = Wait-Until "Worker to acknowledge duplicate $($first.id)" {
        $workerLogs = docker compose --file (Join-Path $PSScriptRoot '../compose.yaml') logs --no-color worker 2>&1
        if ($LASTEXITCODE -ne 0) { throw 'Could not read Worker logs.' }
        if ($workerLogs | Select-String -SimpleMatch "Handled $($first.id), generation 1: Duplicate") { return $true }
    }
    $historyAfterReplay = Invoke-RestMethod "$api/api/notifications/$($first.id)/attempts" -TimeoutSec 5
    if ($historyAfterReplay.total -ne 1) { throw 'RabbitMQ replay created a second delivery attempt.' }
    Assert-Mail $payload

    $pagePayload = New-SmokePayload 'pagination'
    $older = Submit-Notification $pagePayload ([guid]::NewGuid().ToString())
    $newer = Submit-Notification $pagePayload ([guid]::NewGuid().ToString())
    $recipient = [uri]::EscapeDataString($pagePayload.recipient)
    $listingUri = "$api/api/notifications?recipient=$recipient&pageSize=1"
    $pageOne = Invoke-RestMethod $listingUri -TimeoutSec 5
    if ($pageOne.items[0].id -ne $newer.id -or $pageOne.nextCursor -ne $newer.id) {
        throw 'Expected the newest notification and its cursor.'
    }
    $null = Submit-Notification $pagePayload ([guid]::NewGuid().ToString())
    $pageTwo = Invoke-RestMethod "$listingUri&cursor=$($pageOne.nextCursor)" -TimeoutSec 5
    if ($pageTwo.items.Count -ne 1 -or $pageTwo.items[0].id -ne $older.id -or $pageTwo.nextCursor) {
        throw 'Cursor paging shifted after a new insert.'
    }

    # Delete only an empty queue, and only in the isolated test stack.
    $null = Wait-Until 'delivery queue to drain' {
        $queue = Invoke-RabbitManagement 'queues/%2F/notifications.delivery'
        if ($queue.messages -eq 0 -and $queue.consumers -ge 1) { return $true }
    }
    $null = Invoke-RabbitManagement 'queues/%2F/notifications.delivery?if-empty=true' 'Delete'
    $null = Wait-Until 'delivery consumer to resubscribe without a new publish' {
        try {
            $queue = Invoke-RabbitManagement 'queues/%2F/notifications.delivery'
            if ($queue.consumers -ge 1) { return $true }
        } catch [Microsoft.PowerShell.Commands.HttpResponseException] {
            if ($_.Exception.Response.StatusCode -ne [System.Net.HttpStatusCode]::NotFound) { throw }
        }
    }
    Write-Host 'The Worker resubscribed after broker cancellation.'

    $outagePayload = New-SmokePayload 'outbox'
    Invoke-Compose 'stop' 'rabbitmq'
    try {
        Wait-ForReadiness $worker 503
        Wait-ForReadiness $api 200
        $queued = Submit-Notification $outagePayload ([guid]::NewGuid().ToString())
        $stored = Invoke-RestMethod "$api/api/notifications/$($queued.id)" -TimeoutSec 5
        if ($stored.status -ne 'Pending' -or $stored.attemptsCount -ne 0) {
            throw 'The notification should remain pending while RabbitMQ is stopped.'
        }
    } finally {
        Invoke-Compose 'start' 'rabbitmq'
    }
    Wait-ForReadiness $worker 200
    $recovered = Wait-ForStatus $queued.id 'Sent'
    if ($recovered.attemptsCount -ne 1) { throw 'Expected one delivery attempt after RabbitMQ recovery.' }
    Assert-Mail $outagePayload
    Write-Host "Outbox delivery recovered without resubmitting $($queued.id)."

    $probeId = [guid]::NewGuid().ToString()
    Invoke-Compose 'stop' 'postgres'
    try {
        Wait-ForReadiness $api 503
        Publish-TestDelivery $probeId
        $quarantined = Assert-DeadLetter $probeId 'ConsumerFailure'
        if ($quarantined.properties.headers.'notification-consumer-failures' -ne 4) {
            throw 'Unexpected failure did not use the initial attempt and three delayed retries.'
        }
    } finally {
        Invoke-Compose 'start' 'postgres'
    }
    Wait-ForReadiness $worker 200
    Write-Host "RabbitMQ replay, cursor paging and bounded consumer retries verified."
}

if ($ExerciseRetry) {
    $failurePayload = New-SmokePayload 'retry'
    Invoke-Compose 'stop' 'mailpit'
    try {
        $pending = Submit-Notification $failurePayload ([guid]::NewGuid().ToString())
        $failed = Wait-ForStatus $pending.id 'Failed'
        if ($failed.attemptsCount -ne $failed.maxAttempts) {
            throw 'Delivery did not exhaust its automatic retry budget.'
        }
        $null = Assert-DeadLetter $failed.id
    } finally {
        Invoke-Compose 'start' 'mailpit'
    }

    $null = Wait-Until 'Mailpit HTTP readiness' {
        try {
            $response = Invoke-WebRequest "$mailpit/api/v1/messages?limit=1" -TimeoutSec 5 -SkipHttpErrorCheck
            if ($response.StatusCode -eq 200) { return $true }
        } catch [System.Net.Http.HttpRequestException], [System.Threading.Tasks.TaskCanceledException] {
            # Mailpit may still be starting.
        }
    }
    $null = Invoke-RestMethod "$api/api/notifications/$($failed.id)/retry" -Method Post -TimeoutSec 5
    $retried = Wait-ForStatus $failed.id 'Sent'
    $attempts = Invoke-RestMethod "$api/api/notifications/$($retried.id)/attempts" -TimeoutSec 5
    if ($attempts.total -ne ($failed.maxAttempts + 1) -or
        $attempts.items[-1].status -ne 'Sent' -or
        @($attempts.items | Where-Object status -eq 'Failed').Count -ne $failed.maxAttempts) {
        throw 'Manual retry did not preserve the failed attempts and record the successful one.'
    }
    Assert-Mail $failurePayload
    Write-Host "Bounded automatic retries and successful manual retry verified for $($retried.id)."
}
