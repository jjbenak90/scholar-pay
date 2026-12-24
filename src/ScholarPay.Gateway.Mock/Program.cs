using ScholarPay.Gateway.Mock.Services;
using ScholarPay.Shared;
using ScholarPay.Shared.Observability;
using ScholarPay.Shared.Security;

var builder = WebApplication.CreateBuilder(args);
builder.AddScholarPayObservability(ServiceNames.GatewayMock);
builder.Services.AddScholarPayApiHardening();
builder.Services.AddControllers();

builder.Services.AddSingleton(sp =>
{
	var config = sp.GetRequiredService<IConfiguration>();
	var bound = config.GetSection(GatewayWebhookOptions.SectionName).Get<GatewayWebhookOptions>()
		?? new GatewayWebhookOptions();

	var envUrl = config["RECONCILIATION_WEBHOOK_URL"];
	var envSecret = config["WEBHOOK_SECRET"];

	return new GatewayWebhookOptions
	{
		ReconciliationWebhookUrl = string.IsNullOrWhiteSpace(envUrl) ? bound.ReconciliationWebhookUrl : envUrl.Trim(),
		Secret = string.IsNullOrWhiteSpace(envSecret) ? bound.Secret : envSecret.Trim(),
		DeliveryDelayMs = bound.DeliveryDelayMs,
	};
});

builder.Services.AddHttpClient(GatewayProcessorService.WebhookClientName);
builder.Services.AddSingleton<ChaosConfigStore>();
builder.Services.AddSingleton<GatewayProcessorService>();

var app = builder.Build();

app.UseScholarPayApiHardening();
app.MapControllers();

app.Run();
