using ScholarPay.Shared.Contracts;

namespace ScholarPay.Reconciliation.Api.Domain;

public static class ReconciliationExceptionStatuses
{
	public const string Open = "Open";
	public const string Replayed = "Replayed";
	public const string Resolved = "Resolved";
	public const string Dismissed = "Dismissed";
}

public static class ReconciliationExceptionSeverities
{
	public const string Critical = "Critical";
	public const string High = "High";
	public const string Medium = "Medium";
}

public static class LedgerEntryStatuses
{
	public const string Succeeded = "Succeeded";
	public const string Failed = "Failed";
}

public static class AuditActions
{
	public const string ExceptionRaised = "EXCEPTION_RAISED";
	public const string ExceptionReplayed = "EXCEPTION_REPLAYED";
	public const string ExceptionResolved = "EXCEPTION_RESOLVED";
	public const string ExceptionDismissed = "EXCEPTION_DISMISSED";
	public const string ReconciliationSweepRun = "RECONCILIATION_SWEEP_RUN";
	public const string ChaosConfigUpdated = "CHAOS_CONFIG_UPDATED";
}

public static class ReconciliationDefaults
{
	public const int MissingSettlementGracePeriodSeconds = 5;
	public const int MinReasonCodeLength = 2;
	public const int MaxReasonCodeLength = 64;
	public const int MaxNotesLength = 500;
}

public sealed record LedgerEntry(
	string PaymentId,
	string EnrollmentId,
	int InstallmentNumber,
	string InstitutionId,
	long ExpectedAmountCents,
	string Currency,
	string Status,
	string? GatewayTransactionId,
	string? ErrorCode,
	string? ErrorMessage,
	bool MovedToDlq,
	string TraceId,
	DateTimeOffset RecordedAtUtc);

public sealed record GatewaySettlementRecord(
	string WebhookId,
	string GatewayTransactionId,
	string PaymentId,
	string InstitutionId,
	long SettledAmountCents,
	string Currency,
	string Status,
	DateTimeOffset SettledAtUtc,
	DateTimeOffset ReceivedAtUtc,
	string? ProcessorNotes = null,
	string RawPayloadJson = "{}");

public sealed record ReconciliationExceptionRecord(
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

public sealed record AuditEntry(
	string Id,
	string Actor,
	string Action,
	string TargetId,
	string? PaymentId,
	string ReasonCode,
	string? Notes,
	string TraceId,
	DateTimeOffset OccurredAtUtc);

public sealed record ReconciliationCandidate(
	string DeduplicationKey,
	string ExceptionType,
	string Severity,
	string PaymentId,
	string InstitutionId,
	long? ExpectedAmountCents,
	long? SettledAmountCents,
	long? DriftAmountCents,
	string Currency,
	string? GatewayTransactionId,
	IReadOnlyList<string> WebhookIds,
	string Summary,
	string TraceId);

public sealed record ReconciliationEvaluationResult(
	int MatchedPaymentCount,
	int PendingSettlementCount,
	IReadOnlyList<ReconciliationCandidate> Candidates,
	long TotalExpectedCents,
	long TotalSettledCents,
	long NetDriftCents);

public sealed record ReconciliationSummary(
	int TotalLedgerEntries,
	int TotalGatewaySettlements,
	int MatchedCount,
	int OpenExceptionCount,
	int ResolvedExceptionCount,
	long TotalExpectedCents,
	long TotalSettledCents,
	long NetDriftCents,
	IReadOnlyDictionary<string, int> OpenByType)
{
	public static IReadOnlyDictionary<string, int> CreateEmptyExceptionCounts() =>
		new Dictionary<string, int>(StringComparer.Ordinal)
		{
			[ExceptionTypes.MissingSettlement] = 0,
			[ExceptionTypes.DuplicateCharge] = 0,
			[ExceptionTypes.AmountMismatch] = 0,
			[ExceptionTypes.OrphanSettlement] = 0,
			[ExceptionTypes.DlqFailure] = 0,
		};
}
