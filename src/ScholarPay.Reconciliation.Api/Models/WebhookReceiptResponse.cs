namespace ScholarPay.Reconciliation.Api.Models;

public sealed record WebhookReceiptResponse(
	string WebhookId,
	string PaymentId,
	string GatewayTransactionId,
	bool Duplicate);
