namespace ScholarPay.Shared.Contracts;

public sealed record GatewayChargeRequest(
	string PaymentId,
	string EnrollmentId,
	int InstallmentNumber,
	string InstitutionId,
	long AmountCents,
	string Currency,
	string PaymentMethodToken,
	string IdempotencyKey);

public sealed record GatewayChargeResponse(
	string GatewayTransactionId,
	string PaymentId,
	long AuthorizedAmountCents,
	string Status,
	DateTimeOffset AuthorizedAtUtc);

public sealed record GatewaySettlementWebhook(
	string WebhookId,
	string GatewayTransactionId,
	string PaymentId,
	string InstitutionId,
	long SettledAmountCents,
	string Currency,
	string Status,
	DateTimeOffset SettledAtUtc,
	string? ProcessorNotes = null);
