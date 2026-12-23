using ScholarPay.Shared;
using ScholarPay.Shared.Observability;

var builder = WebApplication.CreateBuilder(args);
builder.AddScholarPayObservability(ServiceNames.BillingApi);

var app = builder.Build();

app.MapGet("/health", () => Results.Ok(new { status = "healthy", service = ServiceNames.BillingApi }));

app.Run();
