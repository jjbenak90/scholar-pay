using System.Diagnostics;
using System.Text.Json;
using MongoDB.Driver;
using ScholarPay.Billing.Api.Domain;
using ScholarPay.Billing.Api.Infrastructure;
using ScholarPay.Shared.Contracts;
using ScholarPay.Shared.Observability;
using ScholarPay.Shared.Security;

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

public sealed record PaymentSubmissionCommand(
	string IdempotencyKey,
	string EnrollmentId,
	int InstallmentNumber,
	string PaymentMethodToken,
	string CallerId,
	bool IsAdmin,
	bool IsReplay = false);

public sealed record PaymentSubmissionResult(
	PaymentSubmissionStatus Status,
	PaymentRecord? Payment = null,
	string? ErrorMessage = null);

public sealed class PaymentSubmissionService(
	BillingMongoContext mongoContext,
	ScholarPayMetrics metrics,
	ILogger<PaymentSubmissionService> logger)
{
	private const int DuplicateKeyMongoErrorCode = 11000;
	private const int IllegalTransactionOperationMongoErrorCode = 20;
	private const int WriteConflictMongoErrorCode = 112;
	private const int MaxTransactionConflictRetries = 12;
	private const int ConflictRetryMinDelayMs = 10;
	private const int ConflictRetryMaxDelayMs = 40;
	private const int AcceptedStatusCode = StatusCodes.Status202Accepted;
	private const int ShortIdLength = 8;
	private const int Last4Length = 4;

	private static readonly string[] PayableInstallmentStatuses =
	[
		InstallmentStatuses.Due,
		InstallmentStatuses.Upcoming,
		InstallmentStatuses.Failed,
	];

	private static readonly JsonSerializerOptions SerializerOptions = new(JsonSerializerDefaults.Web);

	public async Task<PaymentSubmissionResult> SubmitAsync(
		PaymentSubmissionCommand command,
		CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(command);

		var validation = PaymentSubmissionValidation.ValidateSubmission(
			command.IdempotencyKey,
			command.EnrollmentId,
			command.InstallmentNumber,
			command.PaymentMethodToken);

		if (!validation.IsValid)
		{
			return new PaymentSubmissionResult(
				PaymentSubmissionStatus.ValidationFailed,
				ErrorMessage: validation.ErrorMessage);
		}

		var idempotencyKey = command.IdempotencyKey.Trim();
		var enrollmentId = command.EnrollmentId.Trim();
		var paymentMethodToken = command.PaymentMethodToken.Trim();

		var enrollment = await mongoContext.Enrollments
			.Find(e => e.Id == enrollmentId)
			.FirstOrDefaultAsync(cancellationToken);

		if (enrollment is null)
		{
			return new PaymentSubmissionResult(
				PaymentSubmissionStatus.NotFound,
				ErrorMessage: $"Enrollment '{enrollmentId}' was not found.");
		}

		if (!command.IsAdmin
			&& !string.Equals(enrollment.PayerId, command.CallerId, StringComparison.Ordinal))
		{
			return new PaymentSubmissionResult(
				PaymentSubmissionStatus.Forbidden,
				ErrorMessage: "You do not have permission to submit a payment for this enrollment.");
		}

		var tokenOwnedByAnotherPayer = await mongoContext.PaymentMethods
			.Find(m => m.Token == paymentMethodToken && m.PayerId != enrollment.PayerId)
			.AnyAsync(cancellationToken);

		if (tokenOwnedByAnotherPayer)
		{
			return new PaymentSubmissionResult(
				PaymentSubmissionStatus.Forbidden,
				ErrorMessage: "You do not have permission to use this payment method.");
		}

		var installment = enrollment.Installments
			.FirstOrDefault(i => i.InstallmentNumber == command.InstallmentNumber);

		if (installment is null)
		{
			return new PaymentSubmissionResult(
				PaymentSubmissionStatus.NotFound,
				ErrorMessage: $"Installment #{command.InstallmentNumber} was not found for enrollment '{enrollmentId}'.");
		}

		var payerId = enrollment.PayerId;
		var requestHash = IdempotencyRequestHasher.ComputePaymentHash(
			enrollment.Id,
			installment.InstallmentNumber,
			installment.AmountCents,
			enrollment.Currency,
			paymentMethodToken);

		var existingRecord = await FindExistingIdempotencyRecordAsync(payerId, idempotencyKey, cancellationToken);
		if (existingRecord is not null)
		{
			return ResolveExistingIdempotencyRecord(existingRecord, requestHash);
		}

		if (!PaymentSubmissionValidation.CanSubmitInstallment(installment))
		{
			return new PaymentSubmissionResult(
				PaymentSubmissionStatus.InstallmentNotPayable,
				ErrorMessage: $"Installment #{installment.InstallmentNumber} is currently '{installment.Status}' and cannot be paid.");
		}

		var last4 = await ResolvePaymentMethodLast4Async(payerId, paymentMethodToken, cancellationToken);
		var nowUtc = DateTimeOffset.UtcNow;
		var traceId = Activity.Current?.TraceId.ToString() ?? Guid.NewGuid().ToString("N");
		var paymentId = $"{IdPrefixes.Payment}{Guid.NewGuid().ToString("N")[..ShortIdLength].ToUpperInvariant()}";

		var payment = new PaymentRecord(
			Id: paymentId,
			EnrollmentId: enrollment.Id,
			InstallmentNumber: installment.InstallmentNumber,
			InstitutionId: enrollment.InstitutionId,
			PayerId: payerId,
			AmountCents: installment.AmountCents,
			Currency: enrollment.Currency,
			PaymentMethodToken: paymentMethodToken,
			PaymentMethodLast4: last4,
			IdempotencyKey: idempotencyKey,
			Status: PaymentStatuses.Pending,
			TraceId: traceId,
			CreatedAtUtc: nowUtc,
			UpdatedAtUtc: nowUtc);

		var requestedEvent = new PaymentRequested(
			PaymentId: payment.Id,
			EnrollmentId: payment.EnrollmentId,
			InstallmentNumber: payment.InstallmentNumber,
			InstitutionId: payment.InstitutionId,
			PayerId: payment.PayerId,
			AmountCents: payment.AmountCents,
			Currency: payment.Currency,
			PaymentMethodToken: payment.PaymentMethodToken,
			PaymentMethodLast4: payment.PaymentMethodLast4,
			IdempotencyKey: payment.IdempotencyKey,
			TraceId: payment.TraceId,
			RequestedAtUtc: nowUtc,
			IsReplay: command.IsReplay);

		var idempotencyRecord = new IdempotencyRecord(
			Id: $"IDEM-{Guid.NewGuid().ToString("N")[..ShortIdLength].ToUpperInvariant()}",
			PayerId: payerId,
			IdempotencyKey: idempotencyKey,
			RequestHash: requestHash,
			PaymentId: payment.Id,
			ResponsePayloadJson: JsonSerializer.Serialize(payment, SerializerOptions),
			StatusCode: AcceptedStatusCode,
			CreatedAtUtc: nowUtc);

		var outboxMessage = new OutboxMessage(
			Id: $"OUT-{Guid.NewGuid().ToString("N")[..ShortIdLength].ToUpperInvariant()}",
			EventType: OutboxMessage.PaymentRequestedEventType,
			PayloadJson: JsonSerializer.Serialize(requestedEvent, SerializerOptions),
			TraceId: traceId,
			CreatedAtUtc: nowUtc);

		for (var attempt = 1; ; attempt++)
		{
			try
			{
				await PersistAtomicallyWithOutboxAsync(
					idempotencyRecord,
					payment,
					outboxMessage,
					enrollment.Id,
					installment.InstallmentNumber,
					cancellationToken);
				break;
			}
			catch (InstallmentNoLongerPayableException)
			{
				return new PaymentSubmissionResult(
					PaymentSubmissionStatus.InstallmentNotPayable,
					ErrorMessage: $"Installment #{installment.InstallmentNumber} is no longer payable.");
			}
			catch (MongoWriteException ex) when (ex.WriteError?.Code == DuplicateKeyMongoErrorCode)
			{
				var concurrentWinner = await FindExistingIdempotencyRecordAsync(payerId, idempotencyKey, cancellationToken);
				if (concurrentWinner is not null)
				{
					return ResolveExistingIdempotencyRecord(concurrentWinner, requestHash);
				}

				throw;
			}
			catch (MongoException ex) when (IsTransientTransactionConflict(ex) && attempt < MaxTransactionConflictRetries)
			{
				var concurrentWinner = await FindExistingIdempotencyRecordAsync(payerId, idempotencyKey, cancellationToken);
				if (concurrentWinner is not null)
				{
					return ResolveExistingIdempotencyRecord(concurrentWinner, requestHash);
				}

				var retryDelayMs = Random.Shared.Next(ConflictRetryMinDelayMs, ConflictRetryMaxDelayMs + 1);
				await Task.Delay(retryDelayMs, cancellationToken);
			}
		}

		metrics.RecordPaymentAttempted(enrollment.InstitutionId, command.IsReplay);

		if (logger.IsEnabled(LogLevel.Information))
		{
			var maskedToken = PiiRedactor.MaskToken(paymentMethodToken);
			PaymentSubmissionLog.PaymentQueuedInOutbox(
				logger,
				payment.Id,
				payment.EnrollmentId,
				payment.InstallmentNumber,
				payment.AmountCents,
				maskedToken);
		}

		return new PaymentSubmissionResult(PaymentSubmissionStatus.Created, payment);
	}

	private async Task PersistAtomicallyWithOutboxAsync(
		IdempotencyRecord idempotencyRecord,
		PaymentRecord payment,
		OutboxMessage outboxMessage,
		string enrollmentId,
		int installmentNumber,
		CancellationToken cancellationToken)
	{
		using var session = await mongoContext.Client.StartSessionAsync(cancellationToken: cancellationToken);
		try
		{
			session.StartTransaction();
			await WritePaymentBundleAsync(
				session,
				idempotencyRecord,
				payment,
				outboxMessage,
				enrollmentId,
				installmentNumber,
				cancellationToken);
			await session.CommitTransactionAsync(cancellationToken);
		}
		catch (Exception ex) when (IsTransactionsUnsupported(ex))
		{
			if (session.IsInTransaction)
			{
				await session.AbortTransactionAsync(cancellationToken);
			}

			PaymentSubmissionLog.MongoTransactionsUnavailableFallback(logger);
			await WritePaymentBundleWithoutTransactionAsync(
				idempotencyRecord,
				payment,
				outboxMessage,
				enrollmentId,
				installmentNumber,
				cancellationToken);
		}
		catch
		{
			if (session.IsInTransaction)
			{
				await session.AbortTransactionAsync(cancellationToken);
			}

			throw;
		}
	}

	private async Task WritePaymentBundleAsync(
		IClientSessionHandle session,
		IdempotencyRecord idempotencyRecord,
		PaymentRecord payment,
		OutboxMessage outboxMessage,
		string enrollmentId,
		int installmentNumber,
		CancellationToken cancellationToken)
	{
		await mongoContext.IdempotencyRecords.InsertOneAsync(
			session,
			idempotencyRecord,
			cancellationToken: cancellationToken);

		var enrollmentFilter = BuildPayableInstallmentFilter(enrollmentId, installmentNumber);
		var enrollmentUpdate = Builders<StudentEnrollment>.Update
			.Set("Installments.$.Status", InstallmentStatuses.Processing)
			.Set("Installments.$.PaymentId", payment.Id);

		var updateResult = await mongoContext.Enrollments.UpdateOneAsync(
			session,
			enrollmentFilter,
			enrollmentUpdate,
			cancellationToken: cancellationToken);

		if (updateResult.ModifiedCount != 1)
		{
			throw new InstallmentNoLongerPayableException();
		}

		await mongoContext.Payments.InsertOneAsync(
			session,
			payment,
			cancellationToken: cancellationToken);
		await mongoContext.OutboxMessages.InsertOneAsync(
			session,
			outboxMessage,
			cancellationToken: cancellationToken);
	}

	private async Task WritePaymentBundleWithoutTransactionAsync(
		IdempotencyRecord idempotencyRecord,
		PaymentRecord payment,
		OutboxMessage outboxMessage,
		string enrollmentId,
		int installmentNumber,
		CancellationToken cancellationToken)
	{
		var enrollmentFilter = BuildPayableInstallmentFilter(enrollmentId, installmentNumber);
		var enrollmentUpdate = Builders<StudentEnrollment>.Update
			.Set("Installments.$.Status", InstallmentStatuses.Processing)
			.Set("Installments.$.PaymentId", payment.Id);

		var updateResult = await mongoContext.Enrollments.UpdateOneAsync(
			enrollmentFilter,
			enrollmentUpdate,
			cancellationToken: cancellationToken);

		if (updateResult.ModifiedCount != 1)
		{
			throw new InstallmentNoLongerPayableException();
		}

		await mongoContext.IdempotencyRecords.InsertOneAsync(
			idempotencyRecord,
			cancellationToken: cancellationToken);
		await mongoContext.Payments.InsertOneAsync(
			payment,
			cancellationToken: cancellationToken);
		await mongoContext.OutboxMessages.InsertOneAsync(
			outboxMessage,
			cancellationToken: cancellationToken);
	}

	private static FilterDefinition<StudentEnrollment> BuildPayableInstallmentFilter(
		string enrollmentId,
		int installmentNumber) =>
		Builders<StudentEnrollment>.Filter.And(
			Builders<StudentEnrollment>.Filter.Eq(e => e.Id, enrollmentId),
			Builders<StudentEnrollment>.Filter.ElemMatch(
				e => e.Installments,
				i => i.InstallmentNumber == installmentNumber
					&& PayableInstallmentStatuses.Contains(i.Status)));

	private Task<IdempotencyRecord?> FindExistingIdempotencyRecordAsync(
		string payerId,
		string idempotencyKey,
		CancellationToken cancellationToken) =>
		mongoContext.IdempotencyRecords
			.Find(r => r.PayerId == payerId && r.IdempotencyKey == idempotencyKey)
			.FirstOrDefaultAsync(cancellationToken)!;

	private PaymentSubmissionResult ResolveExistingIdempotencyRecord(
		IdempotencyRecord existing,
		string incomingRequestHash)
	{
		if (!string.Equals(existing.RequestHash, incomingRequestHash, StringComparison.Ordinal))
		{
			PaymentSubmissionLog.IdempotencyKeyConflict(logger, existing.IdempotencyKey, existing.PaymentId);
			return new PaymentSubmissionResult(
				PaymentSubmissionStatus.IdempotencyConflict,
				ErrorMessage: "Idempotency-Key was already used with a different payment payload.");
		}

		var cachedPayment = JsonSerializer.Deserialize<PaymentRecord>(
			existing.ResponsePayloadJson,
			SerializerOptions);

		PaymentSubmissionLog.IdempotentReplayReturned(logger, existing.IdempotencyKey, existing.PaymentId);
		return new PaymentSubmissionResult(PaymentSubmissionStatus.Replayed, cachedPayment);
	}

	private async Task<string> ResolvePaymentMethodLast4Async(
		string payerId,
		string paymentMethodToken,
		CancellationToken cancellationToken)
	{
		var saved = await mongoContext.PaymentMethods
			.Find(m => m.PayerId == payerId && m.Token == paymentMethodToken)
			.FirstOrDefaultAsync(cancellationToken);

		if (saved is not null)
		{
			return saved.Last4;
		}

		var digits = new string(paymentMethodToken.Where(char.IsAsciiDigit).ToArray());
		if (digits.Length >= Last4Length)
		{
			return digits[^Last4Length..];
		}

		return "0000";
	}

	private static bool IsTransactionsUnsupported(Exception exception) =>
		exception is NotSupportedException
		|| (exception is MongoCommandException mongoCommandException
			&& mongoCommandException.Code == IllegalTransactionOperationMongoErrorCode);

	private static bool IsTransientTransactionConflict(MongoException exception) =>
		exception.HasErrorLabel("TransientTransactionError")
		|| exception.HasErrorLabel("UnknownTransactionCommitResult")
		|| (exception is MongoCommandException mongoCommandException
			&& mongoCommandException.Code == WriteConflictMongoErrorCode);

	private sealed class InstallmentNoLongerPayableException : Exception;
}

internal static partial class PaymentSubmissionLog
{
	[LoggerMessage(
		Level = LogLevel.Information,
		Message = "Queued payment {PaymentId} for enrollment {EnrollmentId} installment #{InstallmentNumber} ({AmountCents} cents, token {MaskedToken}) in transactional outbox.")]
	public static partial void PaymentQueuedInOutbox(
		ILogger logger,
		string paymentId,
		string enrollmentId,
		int installmentNumber,
		long amountCents,
		string maskedToken);

	[LoggerMessage(
		Level = LogLevel.Information,
		Message = "Returned cached payment {PaymentId} for replayed Idempotency-Key {IdempotencyKey}.")]
	public static partial void IdempotentReplayReturned(
		ILogger logger,
		string idempotencyKey,
		string paymentId);

	[LoggerMessage(
		Level = LogLevel.Warning,
		Message = "Idempotency-Key {IdempotencyKey} reused with mismatched payload (original payment {PaymentId}).")]
	public static partial void IdempotencyKeyConflict(
		ILogger logger,
		string idempotencyKey,
		string paymentId);

	[LoggerMessage(
		Level = LogLevel.Warning,
		Message = "MongoDB transactions are unavailable on this instance; falling back to non-transactional outbox persistence.")]
	public static partial void MongoTransactionsUnavailableFallback(ILogger logger);
}
