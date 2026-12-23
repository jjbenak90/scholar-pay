using ScholarPay.Gateway.Mock.Services;
using ScholarPay.Shared;
using ScholarPay.Shared.Observability;

var builder = WebApplication.CreateBuilder(args);
builder.AddScholarPayObservability(ServiceNames.GatewayMock);
builder.Services.AddControllers();
builder.Services.AddSingleton<ChaosConfigStore>();

var app = builder.Build();

app.MapControllers();

app.Run();
