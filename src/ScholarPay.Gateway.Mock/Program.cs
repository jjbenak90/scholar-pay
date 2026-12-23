using ScholarPay.Shared;
using ScholarPay.Shared.Observability;

var builder = WebApplication.CreateBuilder(args);
builder.AddScholarPayObservability(ServiceNames.GatewayMock);
builder.Services.AddControllers();

var app = builder.Build();

app.MapControllers();

app.Run();
