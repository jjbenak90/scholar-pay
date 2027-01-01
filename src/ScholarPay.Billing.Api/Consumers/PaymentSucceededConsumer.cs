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
		PaymentSucceededConsumerLog.PaymentMarkedSettled(logger, message.PaymentId, message.GatewayTransactionId);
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

internal static partial class PaymentSucceededConsumerLog
{
	[LoggerMessage(
		Level = LogLevel.Information,
		Message = "Payment {PaymentId} marked Settled (gateway tx {GatewayTransactionId}).")]
	public static partial void PaymentMarkedSettled(ILogger logger, string paymentId, string gatewayTransactionId);
}
