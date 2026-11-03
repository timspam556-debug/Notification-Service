// Worker будет зарегистрирован вместе с обработчиком доставки.
var builder = WebApplication.CreateBuilder(args);
var app = builder.Build();
app.MapGet("/health", () => "Healthy");
app.Run();
