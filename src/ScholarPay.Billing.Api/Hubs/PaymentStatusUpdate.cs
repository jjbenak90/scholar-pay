namespace ScholarPay.Billing.Api.Hubs;

public sealed record PaymentStatusUpdate(
	string PaymentId,
	string EnrollmentId,
	int InstallmentNumber,
	string Status,
	DateTimeOffset UpdatedAtUtc,
	string? GatewayTransactionId = null,
	string? ErrorMessage = null);
