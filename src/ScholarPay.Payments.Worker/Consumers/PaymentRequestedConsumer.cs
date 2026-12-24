using System.Diagnostics;
using MassTransit;
using Microsoft.Extensions.Logging;
using ScholarPay.Payments.Worker.Services;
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

		WorkerConsumerLog.PaymentSucceededPublished(
			logger,
			message.PaymentId,
			gatewayResponse.GatewayTransactionId);
	}
}

public sealed class PaymentRequestedFaultConsumer(
	ScholarPayMetrics metrics,
	ILogger<PaymentRequestedFaultConsumer> logger) : IConsumer<Fault<PaymentRequested>>
{
	private const string DefaultErrorCode = "GATEWAY_EXHAUSTED";
	private const string DefaultErrorMessage = "Payment gateway retries were exhausted and the message moved to the DLQ.";

	public async Task Consume(ConsumeContext<Fault<PaymentRequested>> context)
	{
		var fault = context.Message;
		var original = fault.Message;
		var firstException = fault.Exceptions.FirstOrDefault();

		var errorCode = ResolveErrorCode(firstException);
		var errorMessage = string.IsNullOrWhiteSpace(firstException?.Message)
			? DefaultErrorMessage
			: firstException.Message;

		metrics.RecordPaymentFailed(original.InstitutionId, errorCode, movedToDlq: true);

		var traceId = Activity.Current?.TraceId.ToString() ?? original.TraceId;
		var failedEvent = new PaymentFailed(
			PaymentId: original.PaymentId,
			EnrollmentId: original.EnrollmentId,
			InstallmentNumber: original.InstallmentNumber,
			InstitutionId: original.InstitutionId,
			AmountCents: original.AmountCents,
			Currency: original.Currency,
			ErrorCode: errorCode,
			ErrorMessage: errorMessage,
			MovedToDlq: true,
			TraceId: traceId,
			FailedAtUtc: DateTimeOffset.UtcNow);

		await context.Publish(failedEvent, context.CancellationToken);
		WorkerConsumerLog.PaymentMovedToDlq(logger, original.PaymentId, errorCode);
	}

	private static string ResolveErrorCode(ExceptionInfo? exceptionInfo)
	{
		if (exceptionInfo is null)
		{
			return DefaultErrorCode;
		}

		if (exceptionInfo.Message.Contains("HTTP 503", StringComparison.OrdinalIgnoreCase))
		{
			return "GATEWAY_503";
		}

		if (exceptionInfo.ExceptionType.Contains("BrokenCircuit", StringComparison.OrdinalIgnoreCase))
		{
			return "GATEWAY_CIRCUIT_OPEN";
		}

		if (exceptionInfo.ExceptionType.Contains("Timeout", StringComparison.OrdinalIgnoreCase))
		{
			return "GATEWAY_TIMEOUT";
		}

		return DefaultErrorCode;
	}
}

internal static partial class WorkerConsumerLog
{
	[LoggerMessage(
		Level = LogLevel.Information,
		Message = "Published PaymentSucceeded for payment {PaymentId} (gateway tx {GatewayTransactionId}).")]
	public static partial void PaymentSucceededPublished(ILogger logger, string paymentId, string gatewayTransactionId);

	[LoggerMessage(
		Level = LogLevel.Error,
		Message = "Payment {PaymentId} exhausted retries and moved to DLQ ({ErrorCode}); published PaymentFailed.")]
	public static partial void PaymentMovedToDlq(ILogger logger, string paymentId, string errorCode);
}
