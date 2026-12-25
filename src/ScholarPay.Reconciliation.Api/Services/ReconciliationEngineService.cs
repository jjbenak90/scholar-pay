using System.Diagnostics;
using System.Text.Json;
using MassTransit;
using Microsoft.Extensions.Logging;
using MongoDB.Driver;
using ScholarPay.Reconciliation.Api.Domain;
using ScholarPay.Reconciliation.Api.Infrastructure;
using ScholarPay.Reconciliation.Api.Models;
using ScholarPay.Shared.Contracts;
using ScholarPay.Shared.Observability;

namespace ScholarPay.Reconciliation.Api.Services;

public enum TriageActionStatus
{
	Succeeded,
	ValidationFailed,
	NotFound,
	InvalidTransition,
}

public sealed record TriageActionResult(
	TriageActionStatus Status,
	ReconciliationExceptionRecord? Exception = null,
	string? ErrorMessage = null);

public sealed class ReconciliationEngineService(
	ReconciliationMongoContext mongoContext,
	IPublishEndpoint publishEndpoint,
	ScholarPayMetrics metrics,
	TimeProvider timeProvider,
	ILogger<ReconciliationEngineService> logger)
{
	private const int DuplicateKeyMongoErrorCode = 11000;
	private const int ShortIdLength = 8;
	private const int DefaultAuditLimit = 100;
	private const int MaxAuditLimit = 500;
	private const string ManualSweepReasonCode = "MANUAL_SWEEP";
	private const string AutoReconciledReasonCode = "SWEEP_RECONCILED";

	private static readonly JsonSerializerOptions SerializerOptions = new(JsonSerializerDefaults.Web);

	public async Task<ReconciliationSweepResponse> RunSweepAsync(
		string actor,
		TimeSpan? gracePeriodOverride = null,
		CancellationToken cancellationToken = default)
	{
		var effectiveGrace = gracePeriodOverride
			?? TimeSpan.FromSeconds(ReconciliationDefaults.MissingSettlementGracePeriodSeconds);
		var nowUtc = timeProvider.GetUtcNow();
		var traceId = ResolveTraceId();

		var ledgerEntries = await mongoContext.LedgerEntries
			.Find(FilterDefinition<LedgerEntry>.Empty)
			.ToListAsync(cancellationToken);
		var settlements = await mongoContext.GatewaySettlements
			.Find(FilterDefinition<GatewaySettlementRecord>.Empty)
			.ToListAsync(cancellationToken);

		var evaluation = ReconciliationMatcher.Evaluate(ledgerEntries, settlements, nowUtc, effectiveGrace);

		var ledgerByPaymentId = ledgerEntries.ToDictionary(l => l.PaymentId, StringComparer.Ordinal);
		var settlementsByPaymentId = settlements
			.GroupBy(s => s.PaymentId, StringComparer.Ordinal)
			.ToDictionary(g => g.Key, g => g.ToArray(), StringComparer.Ordinal);

		var newlyRaisedCount = 0;

		foreach (var candidate in evaluation.Candidates)
		{
			ledgerByPaymentId.TryGetValue(candidate.PaymentId, out var internalLedger);
			settlementsByPaymentId.TryGetValue(candidate.PaymentId, out var gatewayMatches);

			var exceptionRecord = new ReconciliationExceptionRecord(
				Id: $"{IdPrefixes.Exception}{Guid.NewGuid().ToString("N")[..ShortIdLength].ToUpperInvariant()}",
				DeduplicationKey: candidate.DeduplicationKey,
				ExceptionType: candidate.ExceptionType,
				Severity: candidate.Severity,
				Status: ReconciliationExceptionStatuses.Open,
				PaymentId: candidate.PaymentId,
				InstitutionId: candidate.InstitutionId,
				ExpectedAmountCents: candidate.ExpectedAmountCents,
				SettledAmountCents: candidate.SettledAmountCents,
				DriftAmountCents: candidate.DriftAmountCents,
				Currency: candidate.Currency,
				GatewayTransactionId: candidate.GatewayTransactionId,
				WebhookIds: candidate.WebhookIds,
				Summary: candidate.Summary,
				InternalSnapshotJson: internalLedger is null ? null : JsonSerializer.Serialize(internalLedger, SerializerOptions),
				GatewaySnapshotJson: gatewayMatches is { Length: > 0 }
					? JsonSerializer.Serialize(gatewayMatches, SerializerOptions)
					: null,
				TraceId: candidate.TraceId,
				RaisedAtUtc: nowUtc);

			var inserted = await TryInsertExceptionAsync(exceptionRecord, cancellationToken);
			if (!inserted)
			{
				continue;
			}

			newlyRaisedCount++;
			metrics.RecordReconciliationException(exceptionRecord.ExceptionType, exceptionRecord.InstitutionId);

			await AppendAuditEntryAsync(
				actor: actor,
				action: AuditActions.ExceptionRaised,
				targetId: exceptionRecord.Id,
				paymentId: exceptionRecord.PaymentId,
				reasonCode: exceptionRecord.ExceptionType,
				notes: exceptionRecord.Summary,
				traceId: traceId,
				occurredAtUtc: nowUtc,
				cancellationToken: cancellationToken);

			await publishEndpoint.Publish(
				new ReconciliationExceptionRaised(
					ExceptionId: exceptionRecord.Id,
					ExceptionType: exceptionRecord.ExceptionType,
					PaymentId: exceptionRecord.PaymentId,
					InstitutionId: exceptionRecord.InstitutionId,
					TraceId: exceptionRecord.TraceId,
					RaisedAtUtc: nowUtc),
				cancellationToken);
		}

		var activeDedupKeys = evaluation.Candidates
			.Select(c => c.DeduplicationKey)
			.ToHashSet(StringComparer.Ordinal);

		var autoResolvedCount = await AutoResolveHealedExceptionsAsync(
			activeDedupKeys,
			ledgerByPaymentId,
			settlementsByPaymentId,
			actor,
			traceId,
			nowUtc,
			cancellationToken);

		await AppendAuditEntryAsync(
			actor: actor,
			action: AuditActions.ReconciliationSweepRun,
			targetId: "SWEEP",
			paymentId: null,
			reasonCode: ManualSweepReasonCode,
			notes: $"Raised {newlyRaisedCount}, auto-resolved {autoResolvedCount} (matched={evaluation.MatchedPaymentCount}).",
			traceId: traceId,
			occurredAtUtc: nowUtc,
			cancellationToken: cancellationToken);

		var summary = await BuildSummaryAsync(ledgerEntries, settlements, evaluation, cancellationToken);

		ReconciliationEngineLog.SweepCompleted(
			logger,
			newlyRaisedCount,
			autoResolvedCount,
			summary.OpenExceptionCount,
			summary.MatchedCount);

		return new ReconciliationSweepResponse(newlyRaisedCount, autoResolvedCount, summary);
	}

	public async Task<ReconciliationSummary> GetSummaryAsync(CancellationToken cancellationToken = default)
	{
		var ledgerEntries = await mongoContext.LedgerEntries
			.Find(FilterDefinition<LedgerEntry>.Empty)
			.ToListAsync(cancellationToken);
		var settlements = await mongoContext.GatewaySettlements
			.Find(FilterDefinition<GatewaySettlementRecord>.Empty)
			.ToListAsync(cancellationToken);

		var evaluation = ReconciliationMatcher.Evaluate(
			ledgerEntries,
			settlements,
			timeProvider.GetUtcNow(),
			TimeSpan.FromSeconds(ReconciliationDefaults.MissingSettlementGracePeriodSeconds));

		return await BuildSummaryAsync(ledgerEntries, settlements, evaluation, cancellationToken);
	}

	public async Task<IReadOnlyList<ReconciliationExceptionRecord>> GetExceptionsAsync(
		string? status = null,
		string? exceptionType = null,
		string? paymentId = null,
		CancellationToken cancellationToken = default)
	{
		var builder = Builders<ReconciliationExceptionRecord>.Filter;
		var filters = new List<FilterDefinition<ReconciliationExceptionRecord>>();

		if (!string.IsNullOrWhiteSpace(status))
		{
			filters.Add(builder.Eq(e => e.Status, status.Trim()));
		}

		if (!string.IsNullOrWhiteSpace(exceptionType))
		{
			filters.Add(builder.Eq(e => e.ExceptionType, exceptionType.Trim()));
		}

		if (!string.IsNullOrWhiteSpace(paymentId))
		{
			filters.Add(builder.Eq(e => e.PaymentId, paymentId.Trim()));
		}

		var combined = filters.Count == 0 ? FilterDefinition<ReconciliationExceptionRecord>.Empty : builder.And(filters);

		return await mongoContext.Exceptions
			.Find(combined)
			.SortByDescending(e => e.RaisedAtUtc)
			.ToListAsync(cancellationToken);
	}

	public Task<ReconciliationExceptionRecord?> GetExceptionByIdAsync(
		string exceptionId,
		CancellationToken cancellationToken = default) =>
		mongoContext.Exceptions
			.Find(e => e.Id == exceptionId)
			.FirstOrDefaultAsync(cancellationToken)!;

	public async Task<TriageActionResult> ResolveOrDismissExceptionAsync(
		string exceptionId,
		string targetStatus,
		string actor,
		string? reasonCode,
		string? notes,
		CancellationToken cancellationToken = default)
	{
		var validationError = ValidateTriageInputs(reasonCode, notes);
		if (validationError is not null)
		{
			return new TriageActionResult(TriageActionStatus.ValidationFailed, ErrorMessage: validationError);
		}

		var existing = await GetExceptionByIdAsync(exceptionId, cancellationToken);
		if (existing is null)
		{
			return new TriageActionResult(
				TriageActionStatus.NotFound,
				ErrorMessage: $"Reconciliation exception '{exceptionId}' was not found.");
		}

		if (!ReconciliationMatcher.CanTransitionExceptionStatus(existing.Status, targetStatus))
		{
			return new TriageActionResult(
				TriageActionStatus.InvalidTransition,
				ErrorMessage: $"Exception '{exceptionId}' is '{existing.Status}' and cannot transition to '{targetStatus}'.");
		}

		var trimmedReason = reasonCode!.Trim();
		var trimmedNotes = string.IsNullOrWhiteSpace(notes) ? null : notes.Trim();
		var nowUtc = timeProvider.GetUtcNow();
		var traceId = ResolveTraceId();

		var updated = await mongoContext.Exceptions.FindOneAndUpdateAsync(
			e => e.Id == exceptionId && e.Status == existing.Status,
			Builders<ReconciliationExceptionRecord>.Update
				.Set(e => e.Status, targetStatus)
				.Set(e => e.ResolvedAtUtc, nowUtc)
				.Set(e => e.ResolvedBy, actor)
				.Set(e => e.ResolutionReasonCode, trimmedReason)
				.Set(e => e.ResolutionNotes, trimmedNotes),
			new FindOneAndUpdateOptions<ReconciliationExceptionRecord> { ReturnDocument = ReturnDocument.After },
			cancellationToken);

		if (updated is null)
		{
			return new TriageActionResult(
				TriageActionStatus.InvalidTransition,
				ErrorMessage: $"Exception '{exceptionId}' was modified concurrently and could not transition to '{targetStatus}'.");
		}

		var auditAction = string.Equals(targetStatus, ReconciliationExceptionStatuses.Dismissed, StringComparison.Ordinal)
			? AuditActions.ExceptionDismissed
			: AuditActions.ExceptionResolved;

		await AppendAuditEntryAsync(
			actor: actor,
			action: auditAction,
			targetId: updated.Id,
			paymentId: updated.PaymentId,
			reasonCode: trimmedReason,
			notes: trimmedNotes,
			traceId: traceId,
			occurredAtUtc: nowUtc,
			cancellationToken: cancellationToken);

		ReconciliationEngineLog.ExceptionTriaged(logger, updated.Id, targetStatus, actor, trimmedReason);
		return new TriageActionResult(TriageActionStatus.Succeeded, updated);
	}

	public async Task<TriageActionResult> ReplayExceptionAsync(
		string exceptionId,
		string actor,
		string? reasonCode,
		string? notes,
		CancellationToken cancellationToken = default)
	{
		var validationError = ValidateTriageInputs(reasonCode, notes);
		if (validationError is not null)
		{
			return new TriageActionResult(TriageActionStatus.ValidationFailed, ErrorMessage: validationError);
		}

		var existing = await GetExceptionByIdAsync(exceptionId, cancellationToken);
		if (existing is null)
		{
			return new TriageActionResult(
				TriageActionStatus.NotFound,
				ErrorMessage: $"Reconciliation exception '{exceptionId}' was not found.");
		}

		if (!ReconciliationMatcher.CanTransitionExceptionStatus(
			existing.Status,
			ReconciliationExceptionStatuses.Replayed))
		{
			return new TriageActionResult(
				TriageActionStatus.InvalidTransition,
				ErrorMessage: $"Exception '{exceptionId}' is '{existing.Status}' and cannot be replayed.");
		}

		var trimmedReason = reasonCode!.Trim();
		var trimmedNotes = string.IsNullOrWhiteSpace(notes) ? null : notes.Trim();
		var nowUtc = timeProvider.GetUtcNow();
		var traceId = ResolveTraceId();

		var updated = await mongoContext.Exceptions.FindOneAndUpdateAsync(
			e => e.Id == exceptionId && e.Status == existing.Status,
			Builders<ReconciliationExceptionRecord>.Update
				.Set(e => e.Status, ReconciliationExceptionStatuses.Replayed)
				.Set(e => e.ResolvedBy, actor)
				.Set(e => e.ResolutionReasonCode, trimmedReason)
				.Set(e => e.ResolutionNotes, trimmedNotes),
			new FindOneAndUpdateOptions<ReconciliationExceptionRecord> { ReturnDocument = ReturnDocument.After },
			cancellationToken);

		if (updated is null)
		{
			return new TriageActionResult(
				TriageActionStatus.InvalidTransition,
				ErrorMessage: $"Exception '{exceptionId}' was modified concurrently and could not be replayed.");
		}

		await AppendAuditEntryAsync(
			actor: actor,
			action: AuditActions.ExceptionReplayed,
			targetId: updated.Id,
			paymentId: updated.PaymentId,
			reasonCode: trimmedReason,
			notes: trimmedNotes,
			traceId: traceId,
			occurredAtUtc: nowUtc,
			cancellationToken: cancellationToken);

		await publishEndpoint.Publish(
			new PaymentReplayRequested(
				PaymentId: updated.PaymentId,
				ExceptionId: updated.Id,
				RequestedBy: actor,
				ReasonCode: trimmedReason,
				TraceId: traceId,
				RequestedAtUtc: nowUtc),
			cancellationToken);

		ReconciliationEngineLog.ExceptionTriaged(
			logger,
			updated.Id,
			ReconciliationExceptionStatuses.Replayed,
			actor,
			trimmedReason);

		return new TriageActionResult(TriageActionStatus.Succeeded, updated);
	}

	public async Task<IReadOnlyList<AuditEntry>> GetAuditEntriesAsync(
		string? paymentId = null,
		int limit = DefaultAuditLimit,
		CancellationToken cancellationToken = default)
	{
		var boundedLimit = Math.Clamp(limit, 1, MaxAuditLimit);
		var filter = string.IsNullOrWhiteSpace(paymentId)
			? FilterDefinition<AuditEntry>.Empty
			: Builders<AuditEntry>.Filter.Eq(a => a.PaymentId, paymentId.Trim());

		return await mongoContext.AuditEntries
			.Find(filter)
			.SortByDescending(a => a.OccurredAtUtc)
			.Limit(boundedLimit)
			.ToListAsync(cancellationToken);
	}

	public Task AppendChaosAuditEntryAsync(
		string actor,
		string reasonCode,
		string? notes,
		CancellationToken cancellationToken = default) =>
		AppendAuditEntryAsync(
			actor: actor,
			action: AuditActions.ChaosConfigUpdated,
			targetId: "CHAOS_CONFIG",
			paymentId: null,
			reasonCode: reasonCode,
			notes: notes,
			traceId: ResolveTraceId(),
			occurredAtUtc: timeProvider.GetUtcNow(),
			cancellationToken: cancellationToken);

	private async Task<bool> TryInsertExceptionAsync(
		ReconciliationExceptionRecord record,
		CancellationToken cancellationToken)
	{
		try
		{
			await mongoContext.Exceptions.InsertOneAsync(record, cancellationToken: cancellationToken);
			return true;
		}
		catch (MongoWriteException ex) when (ex.WriteError?.Code == DuplicateKeyMongoErrorCode)
		{
			return false;
		}
	}

	private async Task<int> AutoResolveHealedExceptionsAsync(
		HashSet<string> activeDedupKeys,
		Dictionary<string, LedgerEntry> ledgerByPaymentId,
		Dictionary<string, GatewaySettlementRecord[]> settlementsByPaymentId,
		string actor,
		string traceId,
		DateTimeOffset nowUtc,
		CancellationToken cancellationToken)
	{
		var openOrReplayed = await mongoContext.Exceptions
			.Find(e => e.Status == ReconciliationExceptionStatuses.Open
				|| e.Status == ReconciliationExceptionStatuses.Replayed)
			.ToListAsync(cancellationToken);

		var autoResolved = 0;

		foreach (var exception in openOrReplayed)
		{
			if (activeDedupKeys.Contains(exception.DeduplicationKey))
			{
				continue;
			}

			var isCleanlyMatched = ledgerByPaymentId.TryGetValue(exception.PaymentId, out var ledger)
				&& string.Equals(ledger.Status, LedgerEntryStatuses.Succeeded, StringComparison.Ordinal)
				&& settlementsByPaymentId.TryGetValue(exception.PaymentId, out var paymentSettlements)
				&& paymentSettlements.Length == 1
				&& paymentSettlements[0].SettledAmountCents == ledger.ExpectedAmountCents;

			if (!isCleanlyMatched)
			{
				continue;
			}

			var updateResult = await mongoContext.Exceptions.UpdateOneAsync(
				e => e.Id == exception.Id
					&& (e.Status == ReconciliationExceptionStatuses.Open
						|| e.Status == ReconciliationExceptionStatuses.Replayed),
				Builders<ReconciliationExceptionRecord>.Update
					.Set(e => e.Status, ReconciliationExceptionStatuses.Resolved)
					.Set(e => e.ResolvedAtUtc, nowUtc)
					.Set(e => e.ResolvedBy, actor)
					.Set(e => e.ResolutionReasonCode, AutoReconciledReasonCode)
					.Set(e => e.ResolutionNotes, "Automatically reconciled after matching ledger and gateway settlement."),
				cancellationToken: cancellationToken);

			if (updateResult.ModifiedCount == 1)
			{
				autoResolved++;
				await AppendAuditEntryAsync(
					actor: actor,
					action: AuditActions.ExceptionResolved,
					targetId: exception.Id,
					paymentId: exception.PaymentId,
					reasonCode: AutoReconciledReasonCode,
					notes: "Automatically reconciled during sweep.",
					traceId: traceId,
					occurredAtUtc: nowUtc,
					cancellationToken: cancellationToken);
			}
		}

		return autoResolved;
	}

	private async Task<ReconciliationSummary> BuildSummaryAsync(
		List<LedgerEntry> ledgerEntries,
		List<GatewaySettlementRecord> settlements,
		ReconciliationEvaluationResult evaluation,
		CancellationToken cancellationToken)
	{
		var allExceptions = await mongoContext.Exceptions
			.Find(FilterDefinition<ReconciliationExceptionRecord>.Empty)
			.ToListAsync(cancellationToken);

		var openByType = new Dictionary<string, int>(ReconciliationSummary.CreateEmptyExceptionCounts(), StringComparer.Ordinal);
		var openCount = 0;
		var resolvedCount = 0;

		foreach (var ex in allExceptions)
		{
			if (string.Equals(ex.Status, ReconciliationExceptionStatuses.Open, StringComparison.Ordinal)
				|| string.Equals(ex.Status, ReconciliationExceptionStatuses.Replayed, StringComparison.Ordinal))
			{
				openCount++;
				openByType[ex.ExceptionType] = openByType.TryGetValue(ex.ExceptionType, out var count)
					? count + 1
					: 1;
			}
			else
			{
				resolvedCount++;
			}
		}

		return new ReconciliationSummary(
			TotalLedgerEntries: ledgerEntries.Count,
			TotalGatewaySettlements: settlements.Count,
			MatchedCount: evaluation.MatchedPaymentCount,
			OpenExceptionCount: openCount,
			ResolvedExceptionCount: resolvedCount,
			TotalExpectedCents: evaluation.TotalExpectedCents,
			TotalSettledCents: evaluation.TotalSettledCents,
			NetDriftCents: evaluation.NetDriftCents,
			OpenByType: openByType);
	}

	private Task AppendAuditEntryAsync(
		string actor,
		string action,
		string targetId,
		string? paymentId,
		string reasonCode,
		string? notes,
		string traceId,
		DateTimeOffset occurredAtUtc,
		CancellationToken cancellationToken)
	{
		var entry = new AuditEntry(
			Id: $"{IdPrefixes.Audit}{Guid.NewGuid().ToString("N")[..ShortIdLength].ToUpperInvariant()}",
			Actor: actor,
			Action: action,
			TargetId: targetId,
			PaymentId: paymentId,
			ReasonCode: reasonCode,
			Notes: notes,
			TraceId: traceId,
			OccurredAtUtc: occurredAtUtc);

		return mongoContext.AuditEntries.InsertOneAsync(entry, cancellationToken: cancellationToken);
	}

	private static string? ValidateTriageInputs(string? reasonCode, string? notes)
	{
		var reasonValidation = ReconciliationMatcher.ValidateReasonCode(reasonCode);
		if (!reasonValidation.IsValid)
		{
			return reasonValidation.ErrorMessage;
		}

		var notesValidation = ReconciliationMatcher.ValidateNotes(notes);
		return notesValidation.IsValid ? null : notesValidation.ErrorMessage;
	}

	private static string ResolveTraceId() =>
		Activity.Current?.TraceId.ToString() ?? Guid.NewGuid().ToString("N");
}

internal static partial class ReconciliationEngineLog
{
	[LoggerMessage(
		Level = LogLevel.Information,
		Message = "Reconciliation sweep completed: newlyRaised={NewlyRaised}, autoResolved={AutoResolved}, open={OpenCount}, matched={MatchedCount}.")]
	public static partial void SweepCompleted(
		ILogger logger,
		int newlyRaised,
		int autoResolved,
		int openCount,
		int matchedCount);

	[LoggerMessage(
		Level = LogLevel.Information,
		Message = "Reconciliation exception {ExceptionId} transitioned to {TargetStatus} by {Actor} (reason={ReasonCode}).")]
	public static partial void ExceptionTriaged(
		ILogger logger,
		string exceptionId,
		string targetStatus,
		string actor,
		string reasonCode);
}
