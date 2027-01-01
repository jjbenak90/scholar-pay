namespace ScholarPay.Gateway.Mock.Services;

public sealed class GatewayWebhookOptions
{
	public const string SectionName = "Webhook";
	public const int DefaultDeliveryDelayMs = 250;

	public string ReconciliationWebhookUrl { get; init; } = "http://localhost:5002/api/webhooks/settlement";
	public string Secret { get; init; } = "ScholarPay-Dev-WebhookSecret-ReplaceInProduction-2026!";
	public int DeliveryDelayMs { get; init; } = DefaultDeliveryDelayMs;
}
