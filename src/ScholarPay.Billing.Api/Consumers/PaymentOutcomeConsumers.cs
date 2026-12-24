using System.Text.Json;
using MassTransit;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Logging;
using MongoDB.Driver;
using ScholarPay.Billing.Api.Domain;
using ScholarPay.Billing.Api.Hubs;
using ScholarPay.Billing.Api.Infrastructure;
using ScholarPay.Shared.Contracts;

namespace ScholarPay.Billing.Api.Consumers;

public sealed class PaymentSucceededConsumer(
	BillingMongoContext mongoContext,
	IHubContext<PaymentStatusHub, IPaymentStatusClient> hubContext,
	ILogger<PaymentSucceededConsumer> logger) : IConsumer<PaymentSucceeded>
{
	public async Task Consume(ConsumeContext<PaymentSucceeded> context)
	{
		var message = context.Message;
		var cancellationToken = context.CancellationToken;

		var payment = await mongoContext.Payments.FindOneAndUpdateAsync(
			p => p.Id == message.PaymentId,
			Builders<PaymentRecord>.Update
				.Set(p => p.Status, PaymentStatuses.Settled)
				.Set(p => p.GatewayTransactionId, message.GatewayTransactionId)
				.Set(p => p.ErrorCode, null)
				.Set(p => p.ErrorMessage, null)
				.Set(p => p.UpdatedAtUtc, message.ProcessedAtUtc),
			new FindOneAndUpdateOptions<PaymentRecord> { ReturnDocument = ReturnDocument.After },
			cancellationToken);

		var enrollmentFilter = Builders<StudentEnrollment>.Filter.And(
			Builders<StudentEnrollment>.Filter.Eq(e => e.Id, message.EnrollmentId),
			Builders<StudentEnrollment>.Filter.ElemMatch(
				e => e.Installments,
				i => i.InstallmentNumber == message.InstallmentNumber));

		await mongoContext.Enrollments.UpdateOneAsync(
			enrollmentFilter,
			Builders<StudentEnrollment>.Update
				.Set("Installments.$.Status", InstallmentStatuses.Paid)
				.Set("Installments.$.PaymentId", message.PaymentId)
				.Set("Installments.$.PaidAtUtc", message.ProcessedAtUtc),
			cancellationToken: cancellationToken);

		var update = new PaymentStatusUpdate(
			PaymentId: message.PaymentId,
			EnrollmentId: message.EnrollmentId,
			InstallmentNumber: message.InstallmentNumber,
			Status: PaymentStatuses.Settled,
			UpdatedAtUtc: message.ProcessedAtUtc,
			GatewayTransactionId: message.GatewayTransactionId);

		await BroadcastUpdateAsync(hubContext, payment?.PayerId, update);
		PaymentOutcomeLog.PaymentMarkedSettled(logger, message.PaymentId, message.GatewayTransactionId);
	}

	internal static async Task BroadcastUpdateAsync(
		IHubContext<PaymentStatusHub, IPaymentStatusClient> hubContext,
		string? payerId,
		PaymentStatusUpdate update)
	{
		var tasks = new List<Task>
		{
			hubContext.Clients.Group(PaymentStatusHub.AdminGroupName).PaymentStatusChanged(update),
		};

		if (!string.IsNullOrWhiteSpace(payerId))
		{
			tasks.Add(hubContext.Clients.Group(PaymentStatusHub.GetPayerGroupName(payerId)).PaymentStatusChanged(update));
		}

		await Task.WhenAll(tasks);
	}
}

public sealed class PaymentFailedConsumer(
	BillingMongoContext mongoContext,
	IHubContext<PaymentStatusHub, IPaymentStatusClient> hubContext,
	ILogger<PaymentFailedConsumer> logger) : IConsumer<PaymentFailed>
{
	public async Task Consume(ConsumeContext<PaymentFailed> context)
	{
		var message = context.Message;
		var cancellationToken = context.CancellationToken;

		var payment = await mongoContext.Payments.FindOneAndUpdateAsync(
			p => p.Id == message.PaymentId && p.Status != PaymentStatuses.Settled,
			Builders<PaymentRecord>.Update
				.Set(p => p.Status, PaymentStatuses.Failed)
				.Set(p => p.ErrorCode, message.ErrorCode)
				.Set(p => p.ErrorMessage, message.ErrorMessage)
				.Set(p => p.UpdatedAtUtc, message.FailedAtUtc),
			new FindOneAndUpdateOptions<PaymentRecord> { ReturnDocument = ReturnDocument.After },
			cancellationToken);

		if (payment is null)
		{
			var alreadySettled = await mongoContext.Payments
				.Find(p => p.Id == message.PaymentId && p.Status == PaymentStatuses.Settled)
				.AnyAsync(cancellationToken);

			if (alreadySettled)
			{
				PaymentOutcomeLog.PaymentFailureIgnoredAlreadySettled(logger, message.PaymentId, message.ErrorCode);
				return;
			}
		}

		var enrollmentFilter = Builders<StudentEnrollment>.Filter.And(
			Builders<StudentEnrollment>.Filter.Eq(e => e.Id, message.EnrollmentId),
			Builders<StudentEnrollment>.Filter.ElemMatch(
				e => e.Installments,
				i => i.InstallmentNumber == message.InstallmentNumber
					&& i.Status != InstallmentStatuses.Paid));

		await mongoContext.Enrollments.UpdateOneAsync(
			enrollmentFilter,
			Builders<StudentEnrollment>.Update
				.Set("Installments.$.Status", InstallmentStatuses.Failed)
				.Set("Installments.$.PaymentId", message.PaymentId),
			cancellationToken: cancellationToken);

		var update = new PaymentStatusUpdate(
			PaymentId: message.PaymentId,
			EnrollmentId: message.EnrollmentId,
			InstallmentNumber: message.InstallmentNumber,
			Status: PaymentStatuses.Failed,
			UpdatedAtUtc: message.FailedAtUtc,
			ErrorMessage: message.ErrorMessage);

		await PaymentSucceededConsumer.BroadcastUpdateAsync(hubContext, payment?.PayerId, update);
		PaymentOutcomeLog.PaymentMarkedFailed(logger, message.PaymentId, message.ErrorCode, message.MovedToDlq);
	}
}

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
			PaymentOutcomeLog.ReplayPaymentNotFound(logger, message.PaymentId, message.ExceptionId);
			return;
		}

		if (string.Equals(payment.Status, PaymentStatuses.Settled, StringComparison.Ordinal))
		{
			PaymentOutcomeLog.ReplayIgnoredAlreadySettled(logger, payment.Id, message.ExceptionId);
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
			PaymentOutcomeLog.ReplayIgnoredAlreadySettled(logger, payment.Id, message.ExceptionId);
			return;
		}

		var update = new PaymentStatusUpdate(
			PaymentId: payment.Id,
			EnrollmentId: payment.EnrollmentId,
			InstallmentNumber: payment.InstallmentNumber,
			Status: PaymentStatuses.Pending,
			UpdatedAtUtc: nowUtc);

		await PaymentSucceededConsumer.BroadcastUpdateAsync(hubContext, payment.PayerId, update);
		PaymentOutcomeLog.PaymentReplayQueued(logger, payment.Id, message.ExceptionId, message.ReasonCode);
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

internal static partial class PaymentOutcomeLog
{
	[LoggerMessage(
		Level = LogLevel.Information,
		Message = "Payment {PaymentId} marked Settled (gateway tx {GatewayTransactionId}).")]
	public static partial void PaymentMarkedSettled(ILogger logger, string paymentId, string gatewayTransactionId);

	[LoggerMessage(
		Level = LogLevel.Warning,
		Message = "Payment {PaymentId} marked Failed ({ErrorCode}, movedToDlq={MovedToDlq}).")]
	public static partial void PaymentMarkedFailed(ILogger logger, string paymentId, string errorCode, bool movedToDlq);

	[LoggerMessage(
		Level = LogLevel.Warning,
		Message = "Ignored out-of-order PaymentFailed ({ErrorCode}) for already-Settled payment {PaymentId}.")]
	public static partial void PaymentFailureIgnoredAlreadySettled(ILogger logger, string paymentId, string errorCode);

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
