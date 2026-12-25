using ScholarPay.Reconciliation.Api.Controllers;
using ScholarPay.Reconciliation.Api.Infrastructure;
using ScholarPay.Reconciliation.Api.Models;
using ScholarPay.Reconciliation.Api.Services;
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
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton(sp =>
{
	var config = sp.GetRequiredService<IConfiguration>();
	var bound = config.GetSection(WebhookVerificationOptions.SectionName).Get<WebhookVerificationOptions>()
		?? new WebhookVerificationOptions();
	var envSecret = config["WEBHOOK_SECRET"];

	return new WebhookVerificationOptions
	{
		Secret = string.IsNullOrWhiteSpace(envSecret) ? bound.Secret : envSecret.Trim(),
	};
});
builder.Services.AddSingleton(sp =>
{
	var config = sp.GetRequiredService<IConfiguration>();
	var bound = config.GetSection(GatewayChaosProxyOptions.SectionName).Get<GatewayChaosProxyOptions>()
		?? new GatewayChaosProxyOptions();
	var envUrl = config["GATEWAY_BASE_URL"];

	return new GatewayChaosProxyOptions
	{
		BaseUrl = string.IsNullOrWhiteSpace(envUrl) ? bound.BaseUrl : envUrl.Trim(),
	};
});
builder.Services.AddHttpClient(AdminChaosController.GatewayClientName, (sp, client) =>
{
	var gatewayOptions = sp.GetRequiredService<GatewayChaosProxyOptions>();
	client.BaseAddress = new Uri(gatewayOptions.BaseUrl, UriKind.Absolute);
});
builder.Services.AddScoped<WebhookIngestionService>();
builder.Services.AddScoped<ReconciliationEngineService>();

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
