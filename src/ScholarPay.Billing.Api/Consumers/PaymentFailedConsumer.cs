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
				PaymentFailedConsumerLog.PaymentFailureIgnoredAlreadySettled(logger, message.PaymentId, message.ErrorCode);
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
		PaymentFailedConsumerLog.PaymentMarkedFailed(logger, message.PaymentId, message.ErrorCode, message.MovedToDlq);
	}
}

internal static partial class PaymentFailedConsumerLog
{
	[LoggerMessage(
		Level = LogLevel.Warning,
		Message = "Payment {PaymentId} marked Failed ({ErrorCode}, movedToDlq={MovedToDlq}).")]
	public static partial void PaymentMarkedFailed(ILogger logger, string paymentId, string errorCode, bool movedToDlq);

	[LoggerMessage(
		Level = LogLevel.Warning,
		Message = "Ignored out-of-order PaymentFailed ({ErrorCode}) for already-Settled payment {PaymentId}.")]
	public static partial void PaymentFailureIgnoredAlreadySettled(ILogger logger, string paymentId, string errorCode);
}
