using ScholarPay.Shared.Contracts;

namespace ScholarPay.Billing.Api.Domain;

public static class InstitutionTypes
{
	public const string K12 = "K12";
	public const string HigherEd = "HigherEd";
}

public static class PaymentMethodTypes
{
	public const string Card = "Card";
	public const string Ach = "ACH";
}

public static class InstallmentStatuses
{
	public const string Upcoming = "Upcoming";
	public const string Due = "Due";
	public const string Processing = "Processing";
	public const string Paid = "Paid";
	public const string Failed = "Failed";
}

public sealed record Institution(
	string Id,
	string Name,
	string InstitutionType,
	string TermLabel);

public sealed record PaymentPlanTemplate(
	string Id,
	string InstitutionId,
	string Name,
	string Description,
	long TotalTuitionCents,
	long EnrollmentFeeCents,
	int InstallmentCount,
	string Currency,
	bool AllowAutopay,
	DateTimeOffset CreatedAtUtc);

public sealed record Installment(
	int InstallmentNumber,
	DateTimeOffset DueDateUtc,
	long AmountCents,
	string Status,
	string? PaymentId = null,
	DateTimeOffset? PaidAtUtc = null);

public sealed record TokenizedPaymentMethod(
	string Id,
	string PayerId,
	string MethodType,
	string Brand,
	string Token,
	string Last4,
	bool IsDefault,
	DateTimeOffset AddedAtUtc);

public sealed record StudentEnrollment(
	string Id,
	string InstitutionId,
	string PlanTemplateId,
	string StudentName,
	string PayerId,
	string PayerName,
	string PayerEmail,
	long TotalAmountCents,
	string Currency,
	bool AutopayEnabled,
	string? DefaultPaymentMethodToken,
	IReadOnlyList<Installment> Installments,
	DateTimeOffset EnrolledAtUtc);

public sealed record PaymentRecord(
	string Id,
	string EnrollmentId,
	int InstallmentNumber,
	string InstitutionId,
	string PayerId,
	long AmountCents,
	string Currency,
	string PaymentMethodToken,
	string PaymentMethodLast4,
	string IdempotencyKey,
	string Status,
	string TraceId,
	DateTimeOffset CreatedAtUtc,
	DateTimeOffset UpdatedAtUtc,
	string? GatewayTransactionId = null,
	string? ErrorCode = null,
	string? ErrorMessage = null);

public sealed record IdempotencyRecord(
	string Id,
	string PayerId,
	string IdempotencyKey,
	string RequestHash,
	string PaymentId,
	string ResponsePayloadJson,
	int StatusCode,
	DateTimeOffset CreatedAtUtc);

public sealed record OutboxMessage(
	string Id,
	string EventType,
	string PayloadJson,
	string TraceId,
	DateTimeOffset CreatedAtUtc,
	DateTimeOffset? PublishedAtUtc = null,
	int PublishAttempts = 0,
	DateTimeOffset? DeadLetteredAtUtc = null,
	string? LastError = null)
{
	public const int MaxPublishAttempts = 5;
	public static string PaymentRequestedEventType => nameof(PaymentRequested);
}
