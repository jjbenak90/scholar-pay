using ScholarPay.Reconciliation.Api.Infrastructure;
using ScholarPay.Shared;
using ScholarPay.Shared.Observability;
using ScholarPay.Shared.Security;

const string FrontendCorsPolicy = "ScholarPayFrontend";
const string DefaultFrontendOrigin = "http://localhost:4200";

var builder = WebApplication.CreateBuilder(args);
builder.AddScholarPayObservability(ServiceNames.ReconciliationApi);
builder.Services.AddScholarPayApiHardening();
builder.Services.AddControllers();
builder.Services.AddOpenApi();
builder.Services.AddScholarPayAuth(builder.Configuration);
builder.Services.AddReconciliationMongo(builder.Configuration);
builder.Services.AddReconciliationMessaging(builder.Configuration);

var allowedOrigin = builder.Configuration["Frontend:Origin"] ?? DefaultFrontendOrigin;
builder.Services.AddCors(options =>
{
	options.AddPolicy(FrontendCorsPolicy, policy =>
	{
		policy
			.WithOrigins(allowedOrigin)
			.AllowAnyHeader()
			.AllowAnyMethod()
			.AllowCredentials();
	});
});

var app = builder.Build();

app.UseScholarPayApiHardening();
app.UseCors(FrontendCorsPolicy);
app.UseAuthentication();
app.UseAuthorization();

app.MapOpenApi();
app.MapControllers();

app.Run();
