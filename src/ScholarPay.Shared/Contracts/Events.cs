namespace ScholarPay.Shared.Contracts;

public sealed record PaymentRequested(
	string PaymentId,
	string EnrollmentId,
	int InstallmentNumber,
	string InstitutionId,
	string PayerId,
	long AmountCents,
	string Currency,
	string PaymentMethodToken,
	string PaymentMethodLast4,
	string IdempotencyKey,
	string TraceId,
	DateTimeOffset RequestedAtUtc,
	bool IsReplay = false);

public sealed record PaymentSucceeded(
	string PaymentId,
	string EnrollmentId,
	int InstallmentNumber,
	string InstitutionId,
	long AmountCents,
	string Currency,
	string GatewayTransactionId,
	string TraceId,
	DateTimeOffset ProcessedAtUtc);

public sealed record PaymentFailed(
	string PaymentId,
	string EnrollmentId,
	int InstallmentNumber,
	string InstitutionId,
	long AmountCents,
	string Currency,
	string ErrorCode,
	string ErrorMessage,
	bool MovedToDlq,
	string TraceId,
	DateTimeOffset FailedAtUtc);

public sealed record PaymentReplayRequested(
	string PaymentId,
	string ExceptionId,
	string RequestedBy,
	string ReasonCode,
	string TraceId,
	DateTimeOffset RequestedAtUtc);

public sealed record SettlementReceived(
	string WebhookId,
	string GatewayTransactionId,
	string PaymentId,
	string InstitutionId,
	long SettledAmountCents,
	string Currency,
	string Status,
	DateTimeOffset SettledAtUtc);

public sealed record ReconciliationExceptionRaised(
	string ExceptionId,
	string ExceptionType,
	string PaymentId,
	string InstitutionId,
	string TraceId,
	DateTimeOffset RaisedAtUtc);
