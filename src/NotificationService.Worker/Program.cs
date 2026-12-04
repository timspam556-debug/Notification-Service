using System.Net.Mail;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using NotificationService.Core.Delivery;
using NotificationService.Infrastructure;
using NotificationService.Infrastructure.Delivery;
using NotificationService.Infrastructure.Messaging;
using NotificationService.Worker;

var builder = WebApplication.CreateBuilder(args);
builder.Logging.ClearProviders();
builder.Logging.AddJsonConsole();
builder.Services.AddNotificationStorage(builder.Configuration);
builder.Services.AddOptions<RabbitOptions>().BindConfiguration("RabbitMQ");
builder.Services.AddOptions<SmtpOptions>().BindConfiguration("Smtp")
    .Validate(o => o.TimeoutSeconds is >= 1 and <= 120 && o.Port is >= 1 and <= 65535,
        "Invalid SMTP timeout or port.")
    .Validate(o => !string.IsNullOrWhiteSpace(o.Host) && MailAddress.TryCreate(o.From, out _),
        "SMTP requires a host and a valid sender address.")
    .ValidateOnStart();
builder.Services.AddSingleton<RabbitTransport>();
builder.Services.AddSingleton<DeliverySubscription>();
builder.Services.AddHealthChecks().AddCheck<DeliverySubscription>("rabbit-delivery", tags: ["ready"]);
builder.Services.AddScoped<IEmailSender, SmtpEmailSender>();
builder.Services.AddScoped<DeliveryProcessor>();
builder.Services.AddHostedService<OutboxDispatcher>();
builder.Services.AddHostedService<DeliveryConsumer>();
builder.Services.Configure<HostOptions>(o => o.ShutdownTimeout = TimeSpan.FromSeconds(30));

var app = builder.Build();
app.MapHealthChecks("/health", new HealthCheckOptions { Predicate = _ => false });
app.MapHealthChecks("/health/ready", new HealthCheckOptions { Predicate = c => c.Tags.Contains("ready") });
app.Run();
