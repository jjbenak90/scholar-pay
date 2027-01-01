using System.Diagnostics;
using MassTransit;
using Microsoft.Extensions.Logging;
using ScholarPay.Shared.Contracts;
using ScholarPay.Shared.Observability;

namespace ScholarPay.Payments.Worker.Consumers;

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
		PaymentRequestedFaultConsumerLog.PaymentMovedToDlq(logger, original.PaymentId, errorCode);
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

internal static partial class PaymentRequestedFaultConsumerLog
{
	[LoggerMessage(
		Level = LogLevel.Error,
		Message = "Payment {PaymentId} exhausted retries and moved to DLQ ({ErrorCode}); published PaymentFailed.")]
	public static partial void PaymentMovedToDlq(ILogger logger, string paymentId, string errorCode);
}
