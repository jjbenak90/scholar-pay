using System.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;
using Serilog;
using Serilog.Core;
using Serilog.Events;
using Serilog.Formatting.Compact;

namespace ScholarPay.Shared.Observability;

public static class ObservabilityExtensions
{
	private const string OtlpEndpointConfigKey = "OTEL_EXPORTER_OTLP_ENDPOINT";
	private const string MassTransitActivitySource = "MassTransit";

	public static IHostApplicationBuilder AddScholarPayObservability(
		this IHostApplicationBuilder builder,
		string serviceName,
		bool logToStandardError = false)
	{
		ArgumentNullException.ThrowIfNull(builder);
		ArgumentException.ThrowIfNullOrWhiteSpace(serviceName);

		var otlpEndpoint = builder.Configuration[OtlpEndpointConfigKey];
		var hasValidOtlpUri = Uri.TryCreate(otlpEndpoint, UriKind.Absolute, out var otlpUri);

		builder.Services.AddSingleton<ScholarPayMetrics>();

		builder.Services.AddSerilog((_, loggerConfig) =>
		{
			loggerConfig
				.MinimumLevel.Information()
				.MinimumLevel.Override("Microsoft.AspNetCore", LogEventLevel.Warning)
				.MinimumLevel.Override("System.Net.Http.HttpClient", LogEventLevel.Warning)
				.Enrich.FromLogContext()
				.Enrich.WithProperty("service.name", serviceName)
				.Enrich.WithProperty("deployment.environment", builder.Environment.EnvironmentName)
				.Enrich.With<TraceContextEnricher>()
				.WriteTo.Console(
					new RenderedCompactJsonFormatter(),
					standardErrorFromLevel: logToStandardError ? LogEventLevel.Verbose : null);

			if (hasValidOtlpUri && otlpUri is not null)
			{
				loggerConfig.WriteTo.OpenTelemetry(options =>
				{
					options.Endpoint = otlpUri.ToString();
					options.ResourceAttributes = new Dictionary<string, object>
					{
						["service.name"] = serviceName,
						["deployment.environment"] = builder.Environment.EnvironmentName,
					};
				});
			}
		});

		builder.Services
			.AddOpenTelemetry()
			.ConfigureResource(resource => resource
				.AddService(serviceName)
				.AddAttributes(
				[
					new KeyValuePair<string, object>(
						"deployment.environment",
						builder.Environment.EnvironmentName),
				]))
			.WithTracing(tracing =>
			{
				tracing
					.AddSource(ScholarPayMetrics.ActivitySourceName)
					.AddSource(MassTransitActivitySource)
					.AddAspNetCoreInstrumentation()
					.AddHttpClientInstrumentation();

				if (hasValidOtlpUri && otlpUri is not null)
				{
					tracing.AddOtlpExporter(options => options.Endpoint = otlpUri);
				}
			})
			.WithMetrics(metrics =>
			{
				metrics
					.AddMeter(ScholarPayMetrics.MeterName)
					.AddAspNetCoreInstrumentation()
					.AddHttpClientInstrumentation();

				if (hasValidOtlpUri && otlpUri is not null)
				{
					metrics.AddOtlpExporter(options => options.Endpoint = otlpUri);
				}
			});

		return builder;
	}

	private sealed class TraceContextEnricher : ILogEventEnricher
	{
		public void Enrich(LogEvent logEvent, ILogEventPropertyFactory propertyFactory)
		{
			var activity = Activity.Current;
			if (activity is null)
			{
				return;
			}

			logEvent.AddPropertyIfAbsent(
				propertyFactory.CreateProperty("traceId", activity.TraceId.ToString()));
			logEvent.AddPropertyIfAbsent(
				propertyFactory.CreateProperty("spanId", activity.SpanId.ToString()));
		}
	}
}
