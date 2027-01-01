namespace ScholarPay.Billing.Api.Services;

public enum PaymentSubmissionStatus
{
	Created,
	Replayed,
	ValidationFailed,
	NotFound,
	Forbidden,
	IdempotencyConflict,
	InstallmentNotPayable,
}
