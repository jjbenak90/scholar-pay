namespace ScholarPay.Billing.Api.Models;

public sealed record CreatePaymentMethodRequest(
	string MethodType,
	string Brand,
	string Token,
	string Last4,
	bool IsDefault);

public sealed record UpdateAutopayRequest(
	bool AutopayEnabled,
	string? DefaultPaymentMethodToken);

