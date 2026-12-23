using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace ScholarPay.Shared.Observability;

public sealed class ScholarPayMetrics : IDisposable
{
	public const string MeterName = "ScholarPay";
	public const string ActivitySourceName = "ScholarPay";

	public const string PaymentsAttemptedMetric = "scholarpay.payments.attempted";
	public const string PaymentsSucceededMetric = "scholarpay.payments.succeeded";
	public const string PaymentsFailedMetric = "scholarpay.payments.failed";
	public const string ReconciliationExceptionsMetric = "scholarpay.reconciliation.exceptions";
	public const string GatewayDurationMsMetric = "scholarpay.gateway.duration.ms";

	private readonly Meter _meter;
	private readonly Counter<long> _paymentsAttempted;
	private readonly Counter<long> _paymentsSucceeded;
	private readonly Counter<long> _paymentsFailed;
	private readonly Counter<long> _reconciliationExceptions;
	private readonly Histogram<double> _gatewayDurationMs;

	public ActivitySource ActivitySource { get; } = new(ActivitySourceName);

	public ScholarPayMetrics(IMeterFactory meterFactory)
	{
		ArgumentNullException.ThrowIfNull(meterFactory);

		_meter = meterFactory.Create(MeterName);
		_paymentsAttempted = _meter.CreateCounter<long>(
			PaymentsAttemptedMetric,
			description: "Number of tuition payments initiated");
		_paymentsSucceeded = _meter.CreateCounter<long>(
			PaymentsSucceededMetric,
			description: "Number of tuition payments settled successfully");
		_paymentsFailed = _meter.CreateCounter<long>(
			PaymentsFailedMetric,
			description: "Number of tuition payments that failed or moved to DLQ");
		_reconciliationExceptions = _meter.CreateCounter<long>(
			ReconciliationExceptionsMetric,
			description: "Number of reconciliation exceptions raised");
		_gatewayDurationMs = _meter.CreateHistogram<double>(
			GatewayDurationMsMetric,
			unit: "ms",
			description: "Payment gateway call duration in milliseconds");
	}

	public void RecordPaymentAttempted(string institutionId, bool isReplay) =>
		_paymentsAttempted.Add(
			1,
			new KeyValuePair<string, object?>("institution.id", institutionId),
			new KeyValuePair<string, object?>("payment.replay", isReplay));

	public void RecordPaymentSucceeded(string institutionId) =>
		_paymentsSucceeded.Add(
			1,
			new KeyValuePair<string, object?>("institution.id", institutionId));

	public void RecordPaymentFailed(string institutionId, string errorCode, bool movedToDlq) =>
		_paymentsFailed.Add(
			1,
			new KeyValuePair<string, object?>("institution.id", institutionId),
			new KeyValuePair<string, object?>("error.code", errorCode),
			new KeyValuePair<string, object?>("payment.dlq", movedToDlq));

	public void RecordReconciliationException(string institutionId, string exceptionType) =>
		_reconciliationExceptions.Add(
			1,
			new KeyValuePair<string, object?>("institution.id", institutionId),
			new KeyValuePair<string, object?>("exception.type", exceptionType));

	public void RecordGatewayDurationMs(double durationMs, string outcome) =>
		_gatewayDurationMs.Record(
			durationMs,
			new KeyValuePair<string, object?>("gateway.outcome", outcome));

	public void Dispose()
	{
		ActivitySource.Dispose();
		_meter.Dispose();
	}
}
