using System.Collections.Concurrent;
using System.Diagnostics;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using OpenTelemetry.Metrics;
using OpenTelemetry.Trace;
using ScholarPay.Shared;
using ScholarPay.Shared.Contracts;
using ScholarPay.Shared.Observability;
using Serilog;
using Serilog.Core;
using Serilog.Events;
using Xunit;

namespace ScholarPay.UnitTests.Observability;

[Trait("Category", "Observability")]
public sealed class ObservabilityTests
{
	private static readonly string[] AllowedLowCardinalityMetricTags =
	[
		"institution.id",
		"payment.replay",
		"error.code",
		"payment.dlq",
		"exception.type",
		"gateway.outcome",
	];

	private static readonly string[] ForbiddenHighCardinalityOrPiiTags =
	[
		"payer.email",
		"payer.name",
		"payer.id",
		"payment.token",
		"payment.id",
		"idempotency.key",
		"card.pan",
	];

	[Theory]
	[InlineData(true, ServiceNames.BillingApi, typeof(ArgumentNullException))]
	[InlineData(false, null, typeof(ArgumentNullException))]
	[InlineData(false, "", typeof(ArgumentException))]
	[InlineData(false, "   ", typeof(ArgumentException))]
	public void AddScholarPayObservability_InvalidArguments_ThrowsExpectedException(
		bool passNullBuilder,
		string? serviceName,
		Type expectedExceptionType)
	{
		IHostApplicationBuilder? builder = passNullBuilder ? null : Host.CreateApplicationBuilder();

		var action = () => builder!.AddScholarPayObservability(serviceName!);

		action.Should().Throw<ArgumentException>()
			.Where(ex => ex.GetType() == expectedExceptionType);
	}

	[Theory]
	[InlineData(ServiceNames.BillingApi, null, false)]
	[InlineData(ServiceNames.BillingApi, "", false)]
	[InlineData(ServiceNames.GatewayMock, "not-a-valid-uri", false)]
	[InlineData(ServiceNames.PaymentsWorker, "http://127.0.0.1:1", false)]
	[InlineData(ServiceNames.ReconciliationApi, "https://127.0.0.1:1", false)]
	[InlineData(ServiceNames.OpsMcp, null, true)]
	public void AddScholarPayObservability_OtlpEndpointConfigurations_ExportsSpansAndLowCardinalityMetrics(
		string serviceName,
		string? otlpEndpoint,
		bool logToStandardError)
	{
		var exportedActivities = new List<Activity>();
		var exportedMetrics = new List<Metric>();

		var builder = Host.CreateApplicationBuilder();
		if (otlpEndpoint is not null)
		{
			builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
			{
				["OTEL_EXPORTER_OTLP_ENDPOINT"] = otlpEndpoint,
				["OTEL_EXPORTER_OTLP_TIMEOUT"] = "200",
			});
		}

		builder.Services.ConfigureOpenTelemetryTracerProvider(tracer =>
			tracer.AddInMemoryExporter(exportedActivities));
		builder.Services.ConfigureOpenTelemetryMeterProvider(meter =>
			meter.AddInMemoryExporter(exportedMetrics));
		builder.AddScholarPayObservability(serviceName, logToStandardError);

		using var host = builder.Build();
		var tracerProvider = host.Services.GetRequiredService<TracerProvider>();
		var meterProvider = host.Services.GetRequiredService<MeterProvider>();
		var metrics = host.Services.GetRequiredService<ScholarPayMetrics>();

		using (var activity = metrics.ActivitySource.StartActivity("test.payment.pipeline"))
		{
			activity.Should().NotBeNull();
			activity!.SetTag("institution.id", "INST-K12-LINCOLN");
		}

		metrics.RecordPaymentAttempted("INST-K12-LINCOLN", isReplay: false);
		metrics.RecordPaymentSucceeded("INST-K12-LINCOLN");
		metrics.RecordPaymentFailed("INST-K12-LINCOLN", "GATEWAY_503", movedToDlq: true);
		metrics.RecordReconciliationException("INST-K12-LINCOLN", ExceptionTypes.AmountMismatch);
		metrics.RecordGatewayDurationMs(37.5, "authorized");

		tracerProvider.ForceFlush(timeoutMilliseconds: 1000);
		meterProvider.ForceFlush(timeoutMilliseconds: 1000);

		exportedActivities.Should().Contain(a =>
			a.DisplayName == "test.payment.pipeline"
			&& a.TraceId != default);

		var exportedMetricNames = exportedMetrics.Select(m => m.Name).ToArray();
		exportedMetricNames.Should().Contain(
		[
			ScholarPayMetrics.PaymentsAttemptedMetric,
			ScholarPayMetrics.PaymentsSucceededMetric,
			ScholarPayMetrics.PaymentsFailedMetric,
			ScholarPayMetrics.ReconciliationExceptionsMetric,
			ScholarPayMetrics.GatewayDurationMsMetric,
		]);

		// Verify every exported ScholarPay metric emits ONLY low-cardinality tags and ZERO PII tags.
		foreach (var metric in exportedMetrics.Where(m => m.MeterName == ScholarPayMetrics.MeterName))
		{
			foreach (ref readonly var point in metric.GetMetricPoints())
			{
				foreach (var tag in point.Tags)
				{
					AllowedLowCardinalityMetricTags.Should().Contain(
						tag.Key,
						$"metric '{metric.Name}' emitted unexpected tag '{tag.Key}'");
					ForbiddenHighCardinalityOrPiiTags.Should().NotContain(
						tag.Key,
						$"metric '{metric.Name}' must never emit high-cardinality or PII tag '{tag.Key}'");
				}
			}
		}
	}

	[Theory]
	[InlineData(true, false)]
	[InlineData(true, true)]
	[InlineData(false, false)]
	public void AddScholarPayObservability_SerilogEnrichment_CorrelatesTraceAndSpanIdsOnlyWhenActivityActive(
		bool withActiveActivity,
		bool hasPreExistingTraceId)
	{
		var directEvents = new ConcurrentQueue<LogEvent>();
		var hostBuilder = Host.CreateApplicationBuilder();
		hostBuilder.AddScholarPayObservability(ServiceNames.BillingApi);

		using var host = hostBuilder.Build();
		var logger = host.Services.GetRequiredService<ILogger<ObservabilityTests>>();
		var metrics = host.Services.GetRequiredService<ScholarPayMetrics>();
		using var tracerProvider = host.Services.GetRequiredService<TracerProvider>();

		var previousActivity = Activity.Current;
		Activity.Current = null;

		try
		{
			Activity? activeSpan = null;
			if (withActiveActivity)
			{
				activeSpan = metrics.ActivitySource.StartActivity("trace.enrichment.check");
			}

			using (activeSpan)
			{
				ObservabilityTestLog.EnrichmentCheck(logger);

				using var serilogLogger = CreateEnrichedSerilogLogger(
					hostBuilder,
					directEvents,
					hasPreExistingTraceId ? "preset-trace-id" : null);
				serilogLogger.Information("Direct enricher check");

				directEvents.Should().ContainSingle();
				var logEvent = directEvents.Single();
				logEvent.Properties["service.name"].ToString().Should().Contain(ServiceNames.BillingApi);

				if (withActiveActivity)
				{
					activeSpan.Should().NotBeNull();
					logEvent.Properties.Should().ContainKey("traceId");
					logEvent.Properties.Should().ContainKey("spanId");
					var expectedTraceId = hasPreExistingTraceId
						? "preset-trace-id"
						: activeSpan!.TraceId.ToString();
					logEvent.Properties["traceId"].ToString().Trim('"').Should().Be(expectedTraceId);
					logEvent.Properties["spanId"].ToString().Trim('"').Should().Be(activeSpan!.SpanId.ToString());
				}
				else
				{
					logEvent.Properties.Should().NotContainKey("traceId");
					logEvent.Properties.Should().NotContainKey("spanId");
				}
			}
		}
		finally
		{
			Activity.Current = previousActivity;
		}
	}

	[Fact]
	public void ScholarPayMetrics_NullMeterFactory_ThrowsArgumentNullException()
	{
		var action = () => new ScholarPayMetrics(null!);

		action.Should().Throw<ArgumentNullException>().WithParameterName("meterFactory");
	}

	private static Serilog.Core.Logger CreateEnrichedSerilogLogger(
		HostApplicationBuilder builder,
		ConcurrentQueue<LogEvent> sinkQueue,
		string? preExistingTraceId)
	{
		var enricherType = typeof(ObservabilityExtensions).GetNestedType(
			"TraceContextEnricher",
			System.Reflection.BindingFlags.NonPublic);
		enricherType.Should().NotBeNull();
		var enricher = (ILogEventEnricher)Activator.CreateInstance(enricherType!)!;

		var config = new LoggerConfiguration()
			.MinimumLevel.Information()
			.Enrich.WithProperty("service.name", ServiceNames.BillingApi)
			.Enrich.WithProperty("deployment.environment", builder.Environment.EnvironmentName);

		if (preExistingTraceId is not null)
		{
			config = config.Enrich.WithProperty("traceId", preExistingTraceId);
		}

		return config
			.Enrich.With(enricher)
			.WriteTo.Sink(new QueueLogEventSink(sinkQueue))
			.CreateLogger();
	}

	private sealed class QueueLogEventSink(ConcurrentQueue<LogEvent> queue) : ILogEventSink
	{
		public void Emit(LogEvent logEvent) => queue.Enqueue(logEvent);
	}
}

internal static partial class ObservabilityTestLog
{
	[LoggerMessage(
		Level = LogLevel.Information,
		Message = "Observability enrichment verification message")]
	public static partial void EnrichmentCheck(Microsoft.Extensions.Logging.ILogger logger);
}
