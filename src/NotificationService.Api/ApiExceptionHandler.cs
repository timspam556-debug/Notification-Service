using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace NotificationService.Api;

public sealed class ApiExceptionHandler(IProblemDetailsService problems, ILogger<ApiExceptionHandler> logger)
    : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(HttpContext context, Exception exception, CancellationToken ct)
    {
        var status = exception switch
        {
            BadHttpRequestException bad => bad.StatusCode,
            NpgsqlException or DbUpdateException or TimeoutException => 503,
            _ => 500
        };
        logger.LogError(exception, "Request failed: {Method} {Path}, status {Status}",
            context.Request.Method, context.Request.Path, status);
        context.Response.StatusCode = status;
        return await problems.TryWriteAsync(new ProblemDetailsContext
        {
            HttpContext = context,
            ProblemDetails = new ProblemDetails
            {
                Status = status,
                Title = status switch
                {
                    400 => "Некорректный HTTP-запрос",
                    413 => "Превышен размер запроса",
                    503 => "Хранилище временно недоступно",
                    _ => "Ошибка сервиса"
                }
            }
        });
    }
}
