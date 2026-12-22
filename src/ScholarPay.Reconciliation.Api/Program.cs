using ScholarPay.Shared;

var builder = WebApplication.CreateBuilder(args);
var app = builder.Build();

app.MapGet("/health", () => Results.Ok(new { status = "healthy", service = ServiceNames.ReconciliationApi }));

app.Run();
