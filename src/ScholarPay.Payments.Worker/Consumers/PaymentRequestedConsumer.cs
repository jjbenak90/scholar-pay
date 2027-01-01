using System.Diagnostics;
using MassTransit;
using Microsoft.Extensions.Logging;
using ScholarPay.Payments.Worker.Services.Abstractions;
using ScholarPay.Shared.Contracts;
using ScholarPay.Shared.Observability;

namespace ScholarPay.Payments.Worker.Consumers;

public sealed class PaymentRequestedConsumer(
	IGatewayClient gatewayClient,
	ScholarPayMetrics metrics,
	ILogger<PaymentRequestedConsumer> logger) : IConsumer<PaymentRequested>
{
	public async Task Consume(ConsumeContext<PaymentRequested> context)
	{
		var message = context.Message;
		using var activity = metrics.ActivitySource.StartActivity("payment.execute");
		activity?.SetTag("payment.id", message.PaymentId);
		activity?.SetTag("institution.id", message.InstitutionId);
		activity?.SetTag("payment.replay", message.IsReplay);

		var chargeRequest = new GatewayChargeRequest(
			PaymentId: message.PaymentId,
			EnrollmentId: message.EnrollmentId,
			InstallmentNumber: message.InstallmentNumber,
			InstitutionId: message.InstitutionId,
			AmountCents: message.AmountCents,
			Currency: message.Currency,
			PaymentMethodToken: message.PaymentMethodToken,
			IdempotencyKey: message.IdempotencyKey);

		var gatewayResponse = await gatewayClient.AuthorizeChargeAsync(
			chargeRequest,
			context.CancellationToken);

		metrics.RecordPaymentSucceeded(message.InstitutionId);

		var traceId = Activity.Current?.TraceId.ToString() ?? message.TraceId;
		var succeededEvent = new PaymentSucceeded(
			PaymentId: message.PaymentId,
			EnrollmentId: message.EnrollmentId,
			InstallmentNumber: message.InstallmentNumber,
			InstitutionId: message.InstitutionId,
			AmountCents: message.AmountCents,
			Currency: message.Currency,
			GatewayTransactionId: gatewayResponse.GatewayTransactionId,
			TraceId: traceId,
			ProcessedAtUtc: gatewayResponse.AuthorizedAtUtc);

		await context.Publish(succeededEvent, context.CancellationToken);

		PaymentRequestedConsumerLog.PaymentSucceededPublished(
			logger,
			message.PaymentId,
			gatewayResponse.GatewayTransactionId);
	}
}

internal static partial class PaymentRequestedConsumerLog
{
	[LoggerMessage(
		Level = LogLevel.Information,
		Message = "Published PaymentSucceeded for payment {PaymentId} (gateway tx {GatewayTransactionId}).")]
	public static partial void PaymentSucceededPublished(ILogger logger, string paymentId, string gatewayTransactionId);
}
