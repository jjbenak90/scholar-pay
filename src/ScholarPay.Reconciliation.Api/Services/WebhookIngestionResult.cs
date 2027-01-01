using ScholarPay.Reconciliation.Api.Domain;

namespace ScholarPay.Reconciliation.Api.Services;

public sealed record WebhookIngestionResult(
	WebhookIngestionStatus Status,
	GatewaySettlementRecord? Record = null,
	string? ErrorMessage = null);
