using System.Text.Json;
using MassTransit;
using Microsoft.Extensions.Logging;
using MongoDB.Driver;
using ScholarPay.Reconciliation.Api.Domain;
using ScholarPay.Reconciliation.Api.Infrastructure;
using ScholarPay.Shared.Contracts;
using ScholarPay.Shared.Observability;

namespace ScholarPay.Reconciliation.Api.Consumers;

public sealed class LedgerPaymentSucceededConsumer(
	ReconciliationMongoContext mongoContext,
	ILogger<LedgerPaymentSucceededConsumer> logger) : IConsumer<PaymentSucceeded>
{
	public async Task Consume(ConsumeContext<PaymentSucceeded> context)
	{
		var message = context.Message;
		var cancellationToken = context.CancellationToken;

		var entry = new LedgerEntry(
			PaymentId: message.PaymentId,
			EnrollmentId: message.EnrollmentId,
			InstallmentNumber: message.InstallmentNumber,
			InstitutionId: message.InstitutionId,
			ExpectedAmountCents: message.AmountCents,
			Currency: message.Currency,
			Status: LedgerEntryStatuses.Succeeded,
			GatewayTransactionId: message.GatewayTransactionId,
			ErrorCode: null,
			ErrorMessage: null,
			MovedToDlq: false,
			TraceId: message.TraceId,
			RecordedAtUtc: message.ProcessedAtUtc);

		await mongoContext.LedgerEntries.ReplaceOneAsync(
			e => e.PaymentId == entry.PaymentId,
			entry,
			new ReplaceOptions { IsUpsert = true },
			cancellationToken);

		LedgerConsumerLog.LedgerSucceededRecorded(
			logger,
			entry.PaymentId,
			entry.ExpectedAmountCents,
			entry.GatewayTransactionId ?? string.Empty);
	}
}

public sealed class LedgerPaymentFailedConsumer(
	ReconciliationMongoContext mongoContext,
	ScholarPayMetrics metrics,
	ILogger<LedgerPaymentFailedConsumer> logger) : IConsumer<PaymentFailed>
{
	private const int DuplicateKeyMongoErrorCode = 11000;
	private const int ShortIdLength = 8;
	private const string SystemActor = "reconciliation-engine";
	private static readonly JsonSerializerOptions SerializerOptions = new(JsonSerializerDefaults.Web);

	public async Task Consume(ConsumeContext<PaymentFailed> context)
	{
		var message = context.Message;
		var cancellationToken = context.CancellationToken;

		var existing = await mongoContext.LedgerEntries
			.Find(e => e.PaymentId == message.PaymentId)
			.FirstOrDefaultAsync(cancellationToken);

		// Never regress an already-Succeeded ledger entry if a stale PaymentFailed arrives out of order.
		if (existing is not null
			&& string.Equals(existing.Status, LedgerEntryStatuses.Succeeded, StringComparison.Ordinal))
		{
			LedgerConsumerLog.LedgerFailureIgnoredAlreadySucceeded(logger, message.PaymentId, message.ErrorCode);
			return;
		}

		var entry = new LedgerEntry(
			PaymentId: message.PaymentId,
			EnrollmentId: message.EnrollmentId,
			InstallmentNumber: message.InstallmentNumber,
			InstitutionId: message.InstitutionId,
			ExpectedAmountCents: message.AmountCents,
			Currency: message.Currency,
			Status: LedgerEntryStatuses.Failed,
			GatewayTransactionId: null,
			ErrorCode: message.ErrorCode,
			ErrorMessage: message.ErrorMessage,
			MovedToDlq: message.MovedToDlq,
			TraceId: message.TraceId,
			RecordedAtUtc: message.FailedAtUtc);

		await mongoContext.LedgerEntries.ReplaceOneAsync(
			e => e.PaymentId == entry.PaymentId,
			entry,
			new ReplaceOptions { IsUpsert = true },
			cancellationToken);

		LedgerConsumerLog.LedgerFailedRecorded(logger, entry.PaymentId, message.ErrorCode, message.MovedToDlq);

		if (!message.MovedToDlq)
		{
			return;
		}

		var dedupKey = ReconciliationMatcher.BuildDeduplicationKey(ExceptionTypes.DlqFailure, entry.PaymentId);
		var exceptionId = $"{IdPrefixes.Exception}{Guid.NewGuid().ToString("N")[..ShortIdLength].ToUpperInvariant()}";
		var nowUtc = DateTimeOffset.UtcNow;

		var exceptionRecord = new ReconciliationExceptionRecord(
			Id: exceptionId,
			DeduplicationKey: dedupKey,
			ExceptionType: ExceptionTypes.DlqFailure,
			Severity: ReconciliationExceptionSeverities.Critical,
			Status: ReconciliationExceptionStatuses.Open,
			PaymentId: entry.PaymentId,
			InstitutionId: entry.InstitutionId,
			ExpectedAmountCents: entry.ExpectedAmountCents,
			SettledAmountCents: null,
			DriftAmountCents: null,
			Currency: entry.Currency,
			GatewayTransactionId: null,
			WebhookIds: [],
			Summary: $"Payment '{entry.PaymentId}' exhausted retries and moved to RabbitMQ DLQ ({message.ErrorCode}).",
			InternalSnapshotJson: JsonSerializer.Serialize(entry, SerializerOptions),
			GatewaySnapshotJson: null,
			TraceId: entry.TraceId,
			RaisedAtUtc: nowUtc);

		try
		{
			await mongoContext.Exceptions.InsertOneAsync(exceptionRecord, cancellationToken: cancellationToken);
		}
		catch (MongoWriteException ex) when (ex.WriteError?.Code == DuplicateKeyMongoErrorCode)
		{
			LedgerConsumerLog.DuplicateDlqExceptionSkipped(logger, entry.PaymentId, dedupKey);
			return;
		}

		metrics.RecordReconciliationException(ExceptionTypes.DlqFailure, entry.InstitutionId);

		var auditEntry = new AuditEntry(
			Id: $"{IdPrefixes.Audit}{Guid.NewGuid().ToString("N")[..ShortIdLength].ToUpperInvariant()}",
			Actor: SystemActor,
			Action: AuditActions.ExceptionRaised,
			TargetId: exceptionRecord.Id,
			PaymentId: entry.PaymentId,
			ReasonCode: string.IsNullOrWhiteSpace(message.ErrorCode) ? ExceptionTypes.DlqFailure : message.ErrorCode,
			Notes: message.ErrorMessage,
			TraceId: entry.TraceId,
			OccurredAtUtc: nowUtc);

		await mongoContext.AuditEntries.InsertOneAsync(auditEntry, cancellationToken: cancellationToken);

		await context.Publish(
			new ReconciliationExceptionRaised(
				ExceptionId: exceptionRecord.Id,
				ExceptionType: exceptionRecord.ExceptionType,
				PaymentId: exceptionRecord.PaymentId,
				InstitutionId: exceptionRecord.InstitutionId,
				TraceId: exceptionRecord.TraceId,
				RaisedAtUtc: nowUtc),
			cancellationToken);

		LedgerConsumerLog.DlqExceptionRaised(logger, exceptionRecord.Id, entry.PaymentId, message.ErrorCode);
	}
}

internal static partial class LedgerConsumerLog
{
	[LoggerMessage(
		Level = LogLevel.Information,
		Message = "Recorded Succeeded ledger entry for payment {PaymentId} ({AmountCents} cents, gateway tx {GatewayTransactionId}).")]
	public static partial void LedgerSucceededRecorded(
		ILogger logger,
		string paymentId,
		long amountCents,
		string gatewayTransactionId);

	[LoggerMessage(
		Level = LogLevel.Warning,
		Message = "Recorded Failed ledger entry for payment {PaymentId} ({ErrorCode}, movedToDlq={MovedToDlq}).")]
	public static partial void LedgerFailedRecorded(
		ILogger logger,
		string paymentId,
		string errorCode,
		bool movedToDlq);

	[LoggerMessage(
		Level = LogLevel.Warning,
		Message = "Ignored out-of-order PaymentFailed ({ErrorCode}) for already-Succeeded ledger entry {PaymentId}.")]
	public static partial void LedgerFailureIgnoredAlreadySucceeded(
		ILogger logger,
		string paymentId,
		string errorCode);

	[LoggerMessage(
		Level = LogLevel.Warning,
		Message = "Raised DLQ_FAILURE reconciliation exception {ExceptionId} for payment {PaymentId} ({ErrorCode}).")]
	public static partial void DlqExceptionRaised(
		ILogger logger,
		string exceptionId,
		string paymentId,
		string errorCode);

	[LoggerMessage(
		Level = LogLevel.Information,
		Message = "Skipped duplicate DLQ_FAILURE exception for payment {PaymentId} ({DeduplicationKey}).")]
	public static partial void DuplicateDlqExceptionSkipped(
		ILogger logger,
		string paymentId,
		string deduplicationKey);
}
