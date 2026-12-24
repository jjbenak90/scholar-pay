using ScholarPay.Shared;
using ScholarPay.Shared.Observability;
using ScholarPay.Shared.Security;

var builder = WebApplication.CreateBuilder(args);
builder.AddScholarPayObservability(ServiceNames.ReconciliationApi);
builder.Services.AddScholarPayApiHardening();
builder.Services.AddControllers();

var app = builder.Build();

app.UseScholarPayApiHardening();
app.MapControllers();

app.Run();
