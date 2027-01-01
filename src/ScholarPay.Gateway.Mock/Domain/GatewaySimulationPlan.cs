namespace ScholarPay.Gateway.Mock.Domain;

public sealed record GatewaySimulationPlan(
	bool ShouldFailWith503,
	int DelayMs,
	bool EmitSettlementWebhook,
	int SettlementWebhookCount,
	long SettledAmountCents);
