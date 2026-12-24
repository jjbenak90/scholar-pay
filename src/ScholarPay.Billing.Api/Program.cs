using ScholarPay.Billing.Api.Hubs;
using ScholarPay.Billing.Api.Infrastructure;
using ScholarPay.Billing.Api.Services;
using ScholarPay.Shared;
using ScholarPay.Shared.Observability;
using ScholarPay.Shared.Security;

const string FrontendCorsPolicy = "ScholarPayFrontend";
const string DefaultFrontendOrigin = "http://localhost:4200";

var builder = WebApplication.CreateBuilder(args);
builder.AddScholarPayObservability(ServiceNames.BillingApi);
builder.Services.AddScholarPayApiHardening();
builder.Services.AddControllers();
builder.Services.AddSignalR();
builder.Services.AddOpenApi();
builder.Services.AddScholarPayAuth(builder.Configuration);
builder.Services.AddBillingMongo(builder.Configuration);
builder.Services.AddBillingMessaging(builder.Configuration);
builder.Services.AddSingleton<PaymentSubmissionService>();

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
app.MapHub<PaymentStatusHub>(PaymentStatusHub.HubPath);

app.Run();
