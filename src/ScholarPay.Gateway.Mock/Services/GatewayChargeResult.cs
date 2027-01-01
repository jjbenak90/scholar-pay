using ScholarPay.Shared.Contracts;

namespace ScholarPay.Gateway.Mock.Services;

public sealed record GatewayChargeResult(
	GatewayChargeOutcomeStatus Status,
	GatewayChargeResponse? Response = null,
	string? ErrorMessage = null);
