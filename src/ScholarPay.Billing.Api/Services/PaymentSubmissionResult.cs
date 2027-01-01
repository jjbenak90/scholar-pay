using ScholarPay.Billing.Api.Domain;

namespace ScholarPay.Billing.Api.Services;

public sealed record PaymentSubmissionResult(
	PaymentSubmissionStatus Status,
	PaymentRecord? Payment = null,
	string? ErrorMessage = null);
