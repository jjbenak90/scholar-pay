using System.Text.Json;
using MassTransit;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Logging;
using MongoDB.Driver;
using ScholarPay.Billing.Api.Domain;
using ScholarPay.Billing.Api.Hubs;
using ScholarPay.Billing.Api.Hubs.Abstractions;
using ScholarPay.Billing.Api.Infrastructure;
using ScholarPay.Shared.Contracts;

namespace ScholarPay.Billing.Api.Consumers;

public sealed class PaymentReplayRequestedConsumer(
	BillingMongoContext mongoContext,
	IHubContext<PaymentStatusHub, IPaymentStatusClient> hubContext,
	ILogger<PaymentReplayRequestedConsumer> logger) : IConsumer<PaymentReplayRequested>
{
	private const int ShortIdLength = 8;
	private const int IllegalTransactionOperationMongoErrorCode = 20;
	private static readonly JsonSerializerOptions SerializerOptions = new(JsonSerializerDefaults.Web);

	public async Task Consume(ConsumeContext<PaymentReplayRequested> context)
	{
		var message = context.Message;
		var cancellationToken = context.CancellationToken;

		var payment = await mongoContext.Payments
			.Find(p => p.Id == message.PaymentId)
			.FirstOrDefaultAsync(cancellationToken);

		if (payment is null)
		{
			PaymentReplayRequestedConsumerLog.ReplayPaymentNotFound(logger, message.PaymentId, message.ExceptionId);
			return;
		}

		if (string.Equals(payment.Status, PaymentStatuses.Settled, StringComparison.Ordinal))
		{
			PaymentReplayRequestedConsumerLog.ReplayIgnoredAlreadySettled(logger, payment.Id, message.ExceptionId);
			return;
		}

		var nowUtc = DateTimeOffset.UtcNow;
		var replayEvent = new PaymentRequested(
			PaymentId: payment.Id,
			EnrollmentId: payment.EnrollmentId,
			InstallmentNumber: payment.InstallmentNumber,
			InstitutionId: payment.InstitutionId,
			PayerId: payment.PayerId,
			AmountCents: payment.AmountCents,
			Currency: payment.Currency,
			PaymentMethodToken: payment.PaymentMethodToken,
			PaymentMethodLast4: payment.PaymentMethodLast4,
			IdempotencyKey: $"replay-{message.ExceptionId}-{payment.Id}",
			TraceId: message.TraceId,
			RequestedAtUtc: nowUtc,
			IsReplay: true);

		var outboxMessage = new OutboxMessage(
			Id: $"OUT-{Guid.NewGuid().ToString("N")[..ShortIdLength].ToUpperInvariant()}",
			EventType: OutboxMessage.PaymentRequestedEventType,
			PayloadJson: JsonSerializer.Serialize(replayEvent, SerializerOptions),
			TraceId: message.TraceId,
			CreatedAtUtc: nowUtc);

		var replayed = await PersistReplayAtomicallyAsync(payment, outboxMessage, nowUtc, cancellationToken);
		if (!replayed)
		{
			PaymentReplayRequestedConsumerLog.ReplayIgnoredAlreadySettled(logger, payment.Id, message.ExceptionId);
			return;
		}

		var update = new PaymentStatusUpdate(
			PaymentId: payment.Id,
			EnrollmentId: payment.EnrollmentId,
			InstallmentNumber: payment.InstallmentNumber,
			Status: PaymentStatuses.Pending,
			UpdatedAtUtc: nowUtc);

		await PaymentSucceededConsumer.BroadcastUpdateAsync(hubContext, payment.PayerId, update);
		PaymentReplayRequestedConsumerLog.PaymentReplayQueued(logger, payment.Id, message.ExceptionId, message.ReasonCode);
	}

	private async Task<bool> PersistReplayAtomicallyAsync(
		PaymentRecord payment,
		OutboxMessage outboxMessage,
		DateTimeOffset nowUtc,
		CancellationToken cancellationToken)
	{
		using var session = await mongoContext.Client.StartSessionAsync(cancellationToken: cancellationToken);
		try
		{
			session.StartTransaction();
			var applied = await WriteReplayBundleAsync(session, payment, outboxMessage, nowUtc, cancellationToken);
			if (!applied)
			{
				await session.AbortTransactionAsync(cancellationToken);
				return false;
			}

			await session.CommitTransactionAsync(cancellationToken);
			return true;
		}
		catch (Exception ex) when (IsTransactionsUnsupported(ex))
		{
			if (session.IsInTransaction)
			{
				await session.AbortTransactionAsync(cancellationToken);
			}

			return await WriteReplayBundleWithoutTransactionAsync(payment, outboxMessage, nowUtc, cancellationToken);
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

	private async Task<bool> WriteReplayBundleAsync(
		IClientSessionHandle session,
		PaymentRecord payment,
		OutboxMessage outboxMessage,
		DateTimeOffset nowUtc,
		CancellationToken cancellationToken)
	{
		var paymentUpdate = await mongoContext.Payments.UpdateOneAsync(
			session,
			p => p.Id == payment.Id && p.Status != PaymentStatuses.Settled,
			Builders<PaymentRecord>.Update
				.Set(p => p.Status, PaymentStatuses.Pending)
				.Set(p => p.ErrorCode, null)
				.Set(p => p.ErrorMessage, null)
				.Set(p => p.UpdatedAtUtc, nowUtc),
			cancellationToken: cancellationToken);

		if (paymentUpdate.ModifiedCount != 1)
		{
			return false;
		}

		var enrollmentFilter = Builders<StudentEnrollment>.Filter.And(
			Builders<StudentEnrollment>.Filter.Eq(e => e.Id, payment.EnrollmentId),
			Builders<StudentEnrollment>.Filter.ElemMatch(
				e => e.Installments,
				i => i.InstallmentNumber == payment.InstallmentNumber
					&& i.Status != InstallmentStatuses.Paid));

		await mongoContext.Enrollments.UpdateOneAsync(
			session,
			enrollmentFilter,
			Builders<StudentEnrollment>.Update
				.Set("Installments.$.Status", InstallmentStatuses.Processing)
				.Set("Installments.$.PaymentId", payment.Id),
			cancellationToken: cancellationToken);

		await mongoContext.OutboxMessages.InsertOneAsync(
			session,
			outboxMessage,
			cancellationToken: cancellationToken);

		return true;
	}

	private async Task<bool> WriteReplayBundleWithoutTransactionAsync(
		PaymentRecord payment,
		OutboxMessage outboxMessage,
		DateTimeOffset nowUtc,
		CancellationToken cancellationToken)
	{
		var paymentUpdate = await mongoContext.Payments.UpdateOneAsync(
			p => p.Id == payment.Id && p.Status != PaymentStatuses.Settled,
			Builders<PaymentRecord>.Update
				.Set(p => p.Status, PaymentStatuses.Pending)
				.Set(p => p.ErrorCode, null)
				.Set(p => p.ErrorMessage, null)
				.Set(p => p.UpdatedAtUtc, nowUtc),
			cancellationToken: cancellationToken);

		if (paymentUpdate.ModifiedCount != 1)
		{
			return false;
		}

		var enrollmentFilter = Builders<StudentEnrollment>.Filter.And(
			Builders<StudentEnrollment>.Filter.Eq(e => e.Id, payment.EnrollmentId),
			Builders<StudentEnrollment>.Filter.ElemMatch(
				e => e.Installments,
				i => i.InstallmentNumber == payment.InstallmentNumber
					&& i.Status != InstallmentStatuses.Paid));

		await mongoContext.Enrollments.UpdateOneAsync(
			enrollmentFilter,
			Builders<StudentEnrollment>.Update
				.Set("Installments.$.Status", InstallmentStatuses.Processing)
				.Set("Installments.$.PaymentId", payment.Id),
			cancellationToken: cancellationToken);

		await mongoContext.OutboxMessages.InsertOneAsync(outboxMessage, cancellationToken: cancellationToken);
		return true;
	}

	private static bool IsTransactionsUnsupported(Exception exception) =>
		exception is NotSupportedException
		|| (exception is MongoCommandException mongoCommandException
			&& mongoCommandException.Code == IllegalTransactionOperationMongoErrorCode);
}

internal static partial class PaymentReplayRequestedConsumerLog
{
	[LoggerMessage(
		Level = LogLevel.Warning,
		Message = "Replay requested for unknown payment {PaymentId} (exception {ExceptionId}).")]
	public static partial void ReplayPaymentNotFound(ILogger logger, string paymentId, string exceptionId);

	[LoggerMessage(
		Level = LogLevel.Warning,
		Message = "Ignored replay request for already-Settled payment {PaymentId} (exception {ExceptionId}).")]
	public static partial void ReplayIgnoredAlreadySettled(ILogger logger, string paymentId, string exceptionId);

	[LoggerMessage(
		Level = LogLevel.Information,
		Message = "Queued audited replay for payment {PaymentId} (exception {ExceptionId}, reason {ReasonCode}).")]
	public static partial void PaymentReplayQueued(ILogger logger, string paymentId, string exceptionId, string reasonCode);
}
