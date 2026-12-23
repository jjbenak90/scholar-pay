using ScholarPay.Billing.Api.Domain;

namespace ScholarPay.Billing.Api.Models;

public sealed record SubmitPaymentRequest(
	string EnrollmentId,
	int InstallmentNumber,
	string PaymentMethodToken);

public sealed record SubmitPaymentResponse(
	PaymentRecord Payment,
	bool Replayed);

public sealed record AutopayBatchResult(
	int QueuedCount,
	int SkippedCount,
	IReadOnlyList<string> PaymentIds);
