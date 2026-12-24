using System.Diagnostics.Metrics;
using FluentAssertions;
using ScholarPay.Shared.Contracts;
using ScholarPay.Shared.Observability;
using Xunit;

namespace ScholarPay.UnitTests.Observability;

public sealed class ScholarPayMetricsTests
{
	private const string SampleInstitutionId = "INST-001";
	private const double SampleGatewayLatencyMs = 42.5;

	[Fact]
	public void RecordMethods_EmitExpectedCountersAndHistogramWithTags()
	{
		var longMeasurements = new List<(string Name, long Value, Dictionary<string, object?> Tags)>();
		var doubleMeasurements = new List<(string Name, double Value, Dictionary<string, object?> Tags)>();

		using var meterFactory = new TestMeterFactory();
		using var metrics = new ScholarPayMetrics(meterFactory);
		using var listener = new MeterListener();

		listener.InstrumentPublished = (instrument, meterListener) =>
		{
			if (meterFactory.Owns(instrument.Meter)
				&& string.Equals(instrument.Meter.Name, ScholarPayMetrics.MeterName, StringComparison.Ordinal))
			{
				meterListener.EnableMeasurementEvents(instrument);
			}
		};

		listener.SetMeasurementEventCallback<long>((instrument, measurement, tags, _) =>
		{
			longMeasurements.Add((instrument.Name, measurement, ToTagDictionary(tags)));
		});

		listener.SetMeasurementEventCallback<double>((instrument, measurement, tags, _) =>
		{
			doubleMeasurements.Add((instrument.Name, measurement, ToTagDictionary(tags)));
		});

		listener.Start();

		metrics.RecordPaymentAttempted(SampleInstitutionId, isReplay: false);
		metrics.RecordPaymentSucceeded(SampleInstitutionId);
		metrics.RecordPaymentFailed(SampleInstitutionId, "GATEWAY_503", movedToDlq: true);
		metrics.RecordReconciliationException(SampleInstitutionId, ExceptionTypes.MissingSettlement);
		metrics.RecordGatewayDurationMs(SampleGatewayLatencyMs, "authorized");

		longMeasurements.Should().ContainSingle(m =>
			m.Name == ScholarPayMetrics.PaymentsAttemptedMetric
			&& m.Value == 1
			&& Equals(m.Tags["institution.id"], SampleInstitutionId)
			&& Equals(m.Tags["payment.replay"], false));

		longMeasurements.Should().ContainSingle(m =>
			m.Name == ScholarPayMetrics.PaymentsSucceededMetric
			&& m.Value == 1
			&& Equals(m.Tags["institution.id"], SampleInstitutionId));

		longMeasurements.Should().ContainSingle(m =>
			m.Name == ScholarPayMetrics.PaymentsFailedMetric
			&& m.Value == 1
			&& Equals(m.Tags["error.code"], "GATEWAY_503")
			&& Equals(m.Tags["payment.dlq"], true));

		longMeasurements.Should().ContainSingle(m =>
			m.Name == ScholarPayMetrics.ReconciliationExceptionsMetric
			&& m.Value == 1
			&& Equals(m.Tags["exception.type"], ExceptionTypes.MissingSettlement));

		doubleMeasurements.Should().ContainSingle(m =>
			m.Name == ScholarPayMetrics.GatewayDurationMsMetric
			&& Math.Abs(m.Value - SampleGatewayLatencyMs) < 0.001
			&& Equals(m.Tags["gateway.outcome"], "authorized"));
	}

	private static Dictionary<string, object?> ToTagDictionary(ReadOnlySpan<KeyValuePair<string, object?>> tags)
	{
		var dict = new Dictionary<string, object?>(StringComparer.Ordinal);
		foreach (var tag in tags)
		{
			dict[tag.Key] = tag.Value;
		}

		return dict;
	}

	private sealed class TestMeterFactory : IMeterFactory
	{
		private readonly List<Meter> _meters = [];
		public bool Owns(Meter meter) => _meters.Any(m => ReferenceEquals(m, meter));

		public Meter Create(MeterOptions options)
		{
			var meter = new Meter(options);
			_meters.Add(meter);
			return meter;
		}

		public void Dispose()
		{
			foreach (var meter in _meters)
			{
				meter.Dispose();
			}
		}
	}
}
