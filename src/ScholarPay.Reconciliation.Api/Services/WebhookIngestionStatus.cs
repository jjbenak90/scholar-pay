namespace ScholarPay.Reconciliation.Api.Services;

public enum WebhookIngestionStatus
{
	Accepted,
	Duplicate,
	InvalidSignature,
	InvalidPayload,
}
