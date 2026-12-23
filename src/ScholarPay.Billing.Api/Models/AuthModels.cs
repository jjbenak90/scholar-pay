namespace ScholarPay.Billing.Api.Models;

public sealed record DemoTokenRequest(string Role);

public sealed record DemoTokenResponse(
	string Token,
	string Role,
	string UserId,
	string DisplayName,
	string Email);
