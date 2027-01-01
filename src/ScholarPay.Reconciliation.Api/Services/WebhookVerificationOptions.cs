namespace ScholarPay.Reconciliation.Api.Services;

public sealed class WebhookVerificationOptions
{
	public const string SectionName = "Webhook";
	public const string DefaultSecret = "ScholarPay-Dev-WebhookSecret-ReplaceInProduction-2026!";

	public string Secret { get; init; } = DefaultSecret;
}
