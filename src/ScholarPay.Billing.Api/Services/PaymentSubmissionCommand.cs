namespace ScholarPay.Billing.Api.Services;

public sealed record PaymentSubmissionCommand(
	string IdempotencyKey,
	string EnrollmentId,
	int InstallmentNumber,
	string PaymentMethodToken,
	string CallerId,
	bool IsAdmin,
	bool IsReplay = false);
