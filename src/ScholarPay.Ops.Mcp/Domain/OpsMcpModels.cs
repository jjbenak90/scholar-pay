namespace ScholarPay.Ops.Mcp.Domain;

public sealed record ReconciliationSummaryDto(
	int TotalLedgerEntries,
	int TotalGatewaySettlements,
	int MatchedCount,
	int OpenExceptionCount,
	int ResolvedExceptionCount,
	long TotalExpectedCents,
	long TotalSettledCents,
	long NetDriftCents,
	IReadOnlyDictionary<string, int> OpenByType);

public sealed record ReconciliationExceptionDto(
	string Id,
	string DeduplicationKey,
	string ExceptionType,
	string Severity,
	string Status,
	string PaymentId,
	string InstitutionId,
	long? ExpectedAmountCents,
	long? SettledAmountCents,
	long? DriftAmountCents,
	string Currency,
	string? GatewayTransactionId,
	IReadOnlyList<string> WebhookIds,
	string Summary,
	string? InternalSnapshotJson,
	string? GatewaySnapshotJson,
	string TraceId,
	DateTimeOffset RaisedAtUtc,
	DateTimeOffset? ResolvedAtUtc = null,
	string? ResolvedBy = null,
	string? ResolutionReasonCode = null,
	string? ResolutionNotes = null);

public sealed record ReconciliationSweepResultDto(
	int NewlyRaisedCount,
	int AutoResolvedCount,
	ReconciliationSummaryDto Summary);

public sealed record AuditEntryDto(
	string Id,
	string Actor,
	string Action,
	string TargetId,
	string? PaymentId,
	string ReasonCode,
	string? Notes,
	string TraceId,
	DateTimeOffset OccurredAtUtc);

public sealed record InstallmentDto(
	int InstallmentNumber,
	DateOnly DueDate,
	long AmountCents,
	string Status,
	string? PaymentId,
	DateTimeOffset? PaidAtUtc);

public sealed record EnrollmentDto(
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
	IReadOnlyList<InstallmentDto> Installments);

public sealed record PaymentRecordDto(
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

public sealed record TraceLinks(
	string TraceId,
	string GrafanaTempoUrl,
	string AspireTracesUrl);
