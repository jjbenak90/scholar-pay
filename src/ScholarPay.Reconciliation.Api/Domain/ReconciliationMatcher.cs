using System.Text.RegularExpressions;
using ScholarPay.Shared.Contracts;

namespace ScholarPay.Reconciliation.Api.Domain;

public sealed record ValidationOutcome(bool IsValid, string? ErrorMessage = null)
{
	public static ValidationOutcome Valid { get; } = new(true);
	public static ValidationOutcome Invalid(string errorMessage) => new(false, errorMessage);
}

public static partial class ReconciliationMatcher
{
	private const string OrphanFallbackTraceId = "orphan-webhook";

	public static ReconciliationEvaluationResult Evaluate(
		IReadOnlyCollection<LedgerEntry> ledgerEntries,
		IReadOnlyCollection<GatewaySettlementRecord> gatewaySettlements,
		DateTimeOffset evaluatedAtUtc,
		TimeSpan missingSettlementGracePeriod)
	{
		ArgumentNullException.ThrowIfNull(ledgerEntries);
		ArgumentNullException.ThrowIfNull(gatewaySettlements);

		if (missingSettlementGracePeriod < TimeSpan.Zero)
		{
			throw new ArgumentOutOfRangeException(
				nameof(missingSettlementGracePeriod),
				"Grace period must be non-negative.");
		}

		// Deduplicate incoming settlements by WebhookId so repeated inputs stay pure & idempotent.
		var distinctSettlements = gatewaySettlements
			.GroupBy(s => s.WebhookId, StringComparer.Ordinal)
			.Select(g => g.OrderBy(s => s.ReceivedAtUtc).First())
			.OrderBy(s => s.SettledAtUtc)
			.ThenBy(s => s.WebhookId, StringComparer.Ordinal)
			.ToArray();

		var settlementsByPaymentId = distinctSettlements
			.GroupBy(s => s.PaymentId, StringComparer.Ordinal)
			.ToDictionary(g => g.Key, g => g.ToArray(), StringComparer.Ordinal);

		var ledgerByPaymentId = ledgerEntries
			.GroupBy(l => l.PaymentId, StringComparer.Ordinal)
			.Select(g => g.OrderByDescending(l => l.RecordedAtUtc).First())
			.OrderBy(l => l.RecordedAtUtc)
			.ThenBy(l => l.PaymentId, StringComparer.Ordinal)
			.ToDictionary(l => l.PaymentId, StringComparer.Ordinal);

		var candidates = new List<ReconciliationCandidate>();
		var matchedCount = 0;
		var pendingCount = 0;

		long totalExpectedCents = 0;
		long totalSettledCents = 0;

		foreach (var settlement in distinctSettlements)
		{
			totalSettledCents = checked(totalSettledCents + settlement.SettledAmountCents);
		}

		foreach (var entry in ledgerByPaymentId.Values)
		{
			settlementsByPaymentId.TryGetValue(entry.PaymentId, out var matchedSettlements);
			matchedSettlements ??= [];

			if (string.Equals(entry.Status, LedgerEntryStatuses.Failed, StringComparison.Ordinal))
			{
				EvaluateFailedLedgerEntry(entry, matchedSettlements, candidates);
				continue;
			}

			if (!string.Equals(entry.Status, LedgerEntryStatuses.Succeeded, StringComparison.Ordinal))
			{
				continue;
			}

			totalExpectedCents = checked(totalExpectedCents + entry.ExpectedAmountCents);

			EvaluateSucceededLedgerEntry(
				entry,
				matchedSettlements,
				evaluatedAtUtc,
				missingSettlementGracePeriod,
				candidates,
				ref matchedCount,
				ref pendingCount);
		}

		// Detect orphan settlements (gateway settled a PaymentId not recorded in our internal ledger).
		var orphanGroups = settlementsByPaymentId
			.Where(kvp => !ledgerByPaymentId.ContainsKey(kvp.Key))
			.OrderBy(kvp => kvp.Key, StringComparer.Ordinal);

		foreach (var (paymentId, orphanRecords) in orphanGroups)
		{
			var earliestReceived = orphanRecords.Min(s => s.ReceivedAtUtc);
			var elapsed = evaluatedAtUtc - earliestReceived;

			if (elapsed < missingSettlementGracePeriod)
			{
				// Out-of-order settlement arrived ahead of PaymentSucceeded; allow grace window before flagging.
				pendingCount++;
				continue;
			}

			var totalOrphanCents = SumCents(orphanRecords);
			var primary = orphanRecords[0];
			var webhookIds = orphanRecords.Select(s => s.WebhookId).ToArray();

			candidates.Add(new ReconciliationCandidate(
				DeduplicationKey: BuildDeduplicationKey(ExceptionTypes.OrphanSettlement, paymentId),
				ExceptionType: ExceptionTypes.OrphanSettlement,
				Severity: ReconciliationExceptionSeverities.High,
				PaymentId: paymentId,
				InstitutionId: primary.InstitutionId,
				ExpectedAmountCents: 0,
				SettledAmountCents: totalOrphanCents,
				DriftAmountCents: totalOrphanCents,
				Currency: primary.Currency,
				GatewayTransactionId: primary.GatewayTransactionId,
				WebhookIds: webhookIds,
				Summary: $"Gateway reported {orphanRecords.Length} settlement(s) totaling {totalOrphanCents} cents for unknown payment '{paymentId}'.",
				TraceId: OrphanFallbackTraceId));
		}

		var netDriftCents = checked(totalSettledCents - totalExpectedCents);
		return new ReconciliationEvaluationResult(
			MatchedPaymentCount: matchedCount,
			PendingSettlementCount: pendingCount,
			Candidates: candidates,
			TotalExpectedCents: totalExpectedCents,
			TotalSettledCents: totalSettledCents,
			NetDriftCents: netDriftCents);
	}

	public static string BuildDeduplicationKey(string exceptionType, string paymentId) =>
		$"{exceptionType}:{paymentId}";

	public static ValidationOutcome ValidateReasonCode(string? reasonCode)
	{
		if (string.IsNullOrWhiteSpace(reasonCode))
		{
			return ValidationOutcome.Invalid("A reason code is required for all reconciliation triage actions.");
		}

		var trimmed = reasonCode.Trim();
		if (trimmed.Length < ReconciliationDefaults.MinReasonCodeLength
			|| trimmed.Length > ReconciliationDefaults.MaxReasonCodeLength)
		{
			return ValidationOutcome.Invalid(
				$"Reason code must be between {ReconciliationDefaults.MinReasonCodeLength} and {ReconciliationDefaults.MaxReasonCodeLength} characters.");
		}

		if (!ValidReasonCodeRegex().IsMatch(trimmed))
		{
			return ValidationOutcome.Invalid(
				"Reason code may only contain ASCII letters, digits, underscores, and hyphens.");
		}

		return ValidationOutcome.Valid;
	}

	public static ValidationOutcome ValidateNotes(string? notes)
	{
		if (notes is not null && notes.Trim().Length > ReconciliationDefaults.MaxNotesLength)
		{
			return ValidationOutcome.Invalid(
				$"Notes cannot exceed {ReconciliationDefaults.MaxNotesLength} characters.");
		}

		return ValidationOutcome.Valid;
	}

	public static bool CanTransitionExceptionStatus(string currentStatus, string targetStatus) =>
		(currentStatus, targetStatus) switch
		{
			(ReconciliationExceptionStatuses.Open, ReconciliationExceptionStatuses.Replayed) => true,
			(ReconciliationExceptionStatuses.Open, ReconciliationExceptionStatuses.Resolved) => true,
			(ReconciliationExceptionStatuses.Open, ReconciliationExceptionStatuses.Dismissed) => true,
			(ReconciliationExceptionStatuses.Replayed, ReconciliationExceptionStatuses.Resolved) => true,
			(ReconciliationExceptionStatuses.Replayed, ReconciliationExceptionStatuses.Dismissed) => true,
			_ => false,
		};

	private static void EvaluateFailedLedgerEntry(
		LedgerEntry entry,
		GatewaySettlementRecord[] matchedSettlements,
		List<ReconciliationCandidate> candidates)
	{
		if (entry.MovedToDlq)
		{
			long? settledSum = matchedSettlements.Length > 0 ? SumCents(matchedSettlements) : null;
			var webhookIds = matchedSettlements.Select(s => s.WebhookId).ToArray();
			var errorDetail = string.IsNullOrWhiteSpace(entry.ErrorCode) ? "DLQ_EXHAUSTED" : entry.ErrorCode;

			candidates.Add(new ReconciliationCandidate(
				DeduplicationKey: BuildDeduplicationKey(ExceptionTypes.DlqFailure, entry.PaymentId),
				ExceptionType: ExceptionTypes.DlqFailure,
				Severity: ReconciliationExceptionSeverities.Critical,
				PaymentId: entry.PaymentId,
				InstitutionId: entry.InstitutionId,
				ExpectedAmountCents: entry.ExpectedAmountCents,
				SettledAmountCents: settledSum,
				DriftAmountCents: settledSum.HasValue ? checked(settledSum.Value - entry.ExpectedAmountCents) : null,
				Currency: entry.Currency,
				GatewayTransactionId: entry.GatewayTransactionId ?? matchedSettlements.FirstOrDefault()?.GatewayTransactionId,
				WebhookIds: webhookIds,
				Summary: $"Payment '{entry.PaymentId}' exhausted retries and moved to RabbitMQ DLQ ({errorDetail}).",
				TraceId: entry.TraceId));
		}

		// If the gateway settled money despite our internal ledger marking the payment Failed, also flag ORPHAN_SETTLEMENT.
		if (matchedSettlements.Length > 0)
		{
			var settledSum = SumCents(matchedSettlements);
			var primary = matchedSettlements[0];
			var webhookIds = matchedSettlements.Select(s => s.WebhookId).ToArray();

			candidates.Add(new ReconciliationCandidate(
				DeduplicationKey: BuildDeduplicationKey(ExceptionTypes.OrphanSettlement, entry.PaymentId),
				ExceptionType: ExceptionTypes.OrphanSettlement,
				Severity: ReconciliationExceptionSeverities.Critical,
				PaymentId: entry.PaymentId,
				InstitutionId: entry.InstitutionId,
				ExpectedAmountCents: 0,
				SettledAmountCents: settledSum,
				DriftAmountCents: settledSum,
				Currency: primary.Currency,
				GatewayTransactionId: primary.GatewayTransactionId,
				WebhookIds: webhookIds,
				Summary: $"Gateway settled {settledSum} cents for payment '{entry.PaymentId}' that is marked Failed internally.",
				TraceId: entry.TraceId));
		}
	}

	private static void EvaluateSucceededLedgerEntry(
		LedgerEntry entry,
		GatewaySettlementRecord[] matchedSettlements,
		DateTimeOffset evaluatedAtUtc,
		TimeSpan missingSettlementGracePeriod,
		List<ReconciliationCandidate> candidates,
		ref int matchedCount,
		ref int pendingCount)
	{
		if (matchedSettlements.Length == 0)
		{
			var elapsed = evaluatedAtUtc - entry.RecordedAtUtc;
			if (elapsed < missingSettlementGracePeriod)
			{
				pendingCount++;
				return;
			}

			candidates.Add(new ReconciliationCandidate(
				DeduplicationKey: BuildDeduplicationKey(ExceptionTypes.MissingSettlement, entry.PaymentId),
				ExceptionType: ExceptionTypes.MissingSettlement,
				Severity: ReconciliationExceptionSeverities.High,
				PaymentId: entry.PaymentId,
				InstitutionId: entry.InstitutionId,
				ExpectedAmountCents: entry.ExpectedAmountCents,
				SettledAmountCents: 0,
				DriftAmountCents: -entry.ExpectedAmountCents,
				Currency: entry.Currency,
				GatewayTransactionId: entry.GatewayTransactionId,
				WebhookIds: [],
				Summary: $"Internal ledger recorded Succeeded payment '{entry.PaymentId}' ({entry.ExpectedAmountCents} cents) with no matching gateway settlement.",
				TraceId: entry.TraceId));
			return;
		}

		if (matchedSettlements.Length >= 2)
		{
			var totalSettled = SumCents(matchedSettlements);
			var driftCents = checked(totalSettled - entry.ExpectedAmountCents);
			var webhookIds = matchedSettlements.Select(s => s.WebhookId).ToArray();

			candidates.Add(new ReconciliationCandidate(
				DeduplicationKey: BuildDeduplicationKey(ExceptionTypes.DuplicateCharge, entry.PaymentId),
				ExceptionType: ExceptionTypes.DuplicateCharge,
				Severity: ReconciliationExceptionSeverities.Critical,
				PaymentId: entry.PaymentId,
				InstitutionId: entry.InstitutionId,
				ExpectedAmountCents: entry.ExpectedAmountCents,
				SettledAmountCents: totalSettled,
				DriftAmountCents: driftCents,
				Currency: entry.Currency,
				GatewayTransactionId: matchedSettlements[0].GatewayTransactionId,
				WebhookIds: webhookIds,
				Summary: $"Gateway reported {matchedSettlements.Length} distinct settlements totaling {totalSettled} cents for payment '{entry.PaymentId}' (expected {entry.ExpectedAmountCents} cents).",
				TraceId: entry.TraceId));
			return;
		}

		var singleSettlement = matchedSettlements[0];
		var singleDriftCents = checked(singleSettlement.SettledAmountCents - entry.ExpectedAmountCents);
		var currencyMatches = string.Equals(
			singleSettlement.Currency,
			entry.Currency,
			StringComparison.OrdinalIgnoreCase);

		if (singleDriftCents != 0 || !currencyMatches)
		{
			candidates.Add(new ReconciliationCandidate(
				DeduplicationKey: BuildDeduplicationKey(ExceptionTypes.AmountMismatch, entry.PaymentId),
				ExceptionType: ExceptionTypes.AmountMismatch,
				Severity: ReconciliationExceptionSeverities.High,
				PaymentId: entry.PaymentId,
				InstitutionId: entry.InstitutionId,
				ExpectedAmountCents: entry.ExpectedAmountCents,
				SettledAmountCents: singleSettlement.SettledAmountCents,
				DriftAmountCents: singleDriftCents,
				Currency: entry.Currency,
				GatewayTransactionId: singleSettlement.GatewayTransactionId,
				WebhookIds: [singleSettlement.WebhookId],
				Summary: $"Amount/currency mismatch on payment '{entry.PaymentId}': expected {entry.ExpectedAmountCents} {entry.Currency}, gateway settled {singleSettlement.SettledAmountCents} {singleSettlement.Currency} (drift {singleDriftCents} cents).",
				TraceId: entry.TraceId));
			return;
		}

		matchedCount++;
	}

	private static long SumCents(IEnumerable<GatewaySettlementRecord> records)
	{
		long sum = 0;
		foreach (var record in records)
		{
			sum = checked(sum + record.SettledAmountCents);
		}

		return sum;
	}

	[GeneratedRegex(@"\A[A-Za-z0-9_-]{2,64}\z", RegexOptions.CultureInvariant)]
	private static partial Regex ValidReasonCodeRegex();
}
