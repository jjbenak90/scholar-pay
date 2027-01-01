using System.Collections.Concurrent;
using System.Diagnostics.Metrics;
using System.Net;
using FluentAssertions;
using MassTransit;
using MassTransit.Testing;
using Microsoft.Extensions.DependencyInjection;
using Polly.CircuitBreaker;
using Polly.Timeout;
using ScholarPay.Payments.Worker.Consumers;
using ScholarPay.Payments.Worker.Services;
using ScholarPay.Payments.Worker.Services.Abstractions;
using ScholarPay.Shared.Contracts;
using ScholarPay.Shared.Observability;
using Xunit;

namespace ScholarPay.UnitTests.Worker;

[Trait("Category", "Unit")]
public sealed class PaymentRequestedConsumerTests
{
	private const long SampleAmountCents = 84_450;

	[Theory]
	[InlineData("PAY-UNIT001", "INST-K12-LINCOLN", 84_450L, false, "GW-UNIT001")]
	[InlineData("PAY-REPLAY1", "INST-HED-HEARTLAND", 157_125L, true, "GW-REPLAY1")]
	public async Task Consume_GatewayAuthorizes_PublishesPaymentSucceededAndRecordsSuccessMetric(
		string paymentId,
		string institutionId,
		long amountCents,
		bool isReplay,
		string gatewayTxId)
	{
		using var metricCapture = new WorkerMetricCapture();
		var fakeGateway = new StubGatewayClient(request => Task.FromResult(new GatewayChargeResponse(
			GatewayTransactionId: gatewayTxId,
			PaymentId: request.PaymentId,
			AuthorizedAmountCents: request.AmountCents,
			Status: "Authorized",
			AuthorizedAtUtc: DateTimeOffset.UtcNow)));

		await using var provider = BuildServiceProvider(fakeGateway, metricCapture.Metrics);
		var harness = provider.GetRequiredService<ITestHarness>();
		await harness.Start();

		var evt = MakePaymentRequested(paymentId, institutionId, amountCents, isReplay);
		await harness.Bus.Publish(evt);

		(await harness.Consumed.Any<PaymentRequested>()).Should().BeTrue();
		(await harness.Published.Any<PaymentSucceeded>()).Should().BeTrue();

		var published = harness.Published.Select<PaymentSucceeded>().Single().Context.Message;
		published.PaymentId.Should().Be(paymentId);
		published.EnrollmentId.Should().Be(evt.EnrollmentId);
		published.InstallmentNumber.Should().Be(evt.InstallmentNumber);
		published.InstitutionId.Should().Be(institutionId);
		published.AmountCents.Should().Be(amountCents);
		published.Currency.Should().Be(CurrencyCodes.Usd);
		published.GatewayTransactionId.Should().Be(gatewayTxId);
		published.TraceId.Should().NotBeNullOrWhiteSpace();

		metricCapture.SucceededInstitutions.Should().Contain(institutionId);
	}

	public static TheoryData<string, Exception, string> FaultClassificationCases() =>
		new()
		{
			{
				"PAY-FLT-503",
				new GatewayChargeException(
					HttpStatusCode.ServiceUnavailable,
					"GATEWAY_503",
					"Gateway returned HTTP 503 for payment PAY-FLT-503"),
				"GATEWAY_503"
			},
			{
				"PAY-FLT-CB",
				new BrokenCircuitException("Circuit breaker is open for gateway"),
				"GATEWAY_CIRCUIT_OPEN"
			},
			{
				"PAY-FLT-TO",
				new TimeoutRejectedException("Gateway attempt timed out after 5s"),
				"GATEWAY_TIMEOUT"
			},
			{
				"PAY-FLT-NET",
				new HttpRequestException("Connection refused to gateway"),
				"GATEWAY_EXHAUSTED"
			},
			{
				"PAY-FLT-GEN",
				new InvalidOperationException("Unexpected processor error"),
				"GATEWAY_EXHAUSTED"
			},
			{
				"PAY-FLT-BLANK",
				new InvalidOperationException(string.Empty),
				"GATEWAY_EXHAUSTED"
			},
		};

	[Theory]
	[MemberData(nameof(FaultClassificationCases))]
	public async Task FaultConsumer_ExhaustedGatewayFailures_ClassifiesErrorCodePublishesPaymentFailedAndRecordsDlqMetric(
		string paymentId,
		Exception simulatedException,
		string expectedErrorCode)
	{
		using var metricCapture = new WorkerMetricCapture();
		var fakeGateway = new StubGatewayClient(_ => throw simulatedException);

		await using var provider = BuildServiceProvider(fakeGateway, metricCapture.Metrics);
		var harness = provider.GetRequiredService<ITestHarness>();
		await harness.Start();

		var evt = MakePaymentRequested(paymentId, "INST-K12-LINCOLN", SampleAmountCents, isReplay: false);
		await harness.Bus.Publish(evt);

		(await harness.Published.Any<Fault<PaymentRequested>>()).Should().BeTrue();
		(await harness.Published.Any<PaymentFailed>()).Should().BeTrue();

		var failed = harness.Published.Select<PaymentFailed>().Single().Context.Message;
		failed.PaymentId.Should().Be(paymentId);
		failed.EnrollmentId.Should().Be(evt.EnrollmentId);
		failed.InstallmentNumber.Should().Be(evt.InstallmentNumber);
		failed.InstitutionId.Should().Be("INST-K12-LINCOLN");
		failed.AmountCents.Should().Be(SampleAmountCents);
		failed.ErrorCode.Should().Be(expectedErrorCode);
		failed.ErrorMessage.Should().NotBeNullOrWhiteSpace();
		failed.MovedToDlq.Should().BeTrue();

		metricCapture.FailedRecords.Should().ContainSingle(r =>
			r.InstitutionId == "INST-K12-LINCOLN"
			&& r.ErrorCode == expectedErrorCode
			&& r.MovedToDlq);
	}

	private static ServiceProvider BuildServiceProvider(
		IGatewayClient gatewayClient,
		ScholarPayMetrics metrics)
	{
		var services = new ServiceCollection();
		services.AddLogging();
		services.AddSingleton(metrics);
		services.AddSingleton(gatewayClient);
		services.AddMassTransitTestHarness(cfg =>
		{
			cfg.AddConsumer<PaymentRequestedConsumer>();
			cfg.AddConsumer<PaymentRequestedFaultConsumer>();
		});

		return services.BuildServiceProvider(true);
	}

	private static PaymentRequested MakePaymentRequested(
		string paymentId,
		string institutionId,
		long amountCents,
		bool isReplay) =>
		new(
			PaymentId: paymentId,
			EnrollmentId: "ENR-001",
			InstallmentNumber: 1,
			InstitutionId: institutionId,
			PayerId: "fam-001",
			AmountCents: amountCents,
			Currency: CurrencyCodes.Usd,
			PaymentMethodToken: "tok_card_demo4242",
			PaymentMethodLast4: "4242",
			IdempotencyKey: $"idem-{paymentId}",
			TraceId: "trace-unit-001",
			RequestedAtUtc: DateTimeOffset.UtcNow,
			IsReplay: isReplay);

	private sealed class StubGatewayClient(
		Func<GatewayChargeRequest, Task<GatewayChargeResponse>> handler) : IGatewayClient
	{
		public Task<GatewayChargeResponse> AuthorizeChargeAsync(
			GatewayChargeRequest request,
			CancellationToken cancellationToken = default) =>
			handler(request);
	}

	private sealed class WorkerMetricCapture : IDisposable
	{
		private readonly TestMeterFactory _meterFactory = new();
		private readonly MeterListener _listener = new();

		public ScholarPayMetrics Metrics { get; }
		public ConcurrentQueue<string> SucceededInstitutions { get; } = new();
		public ConcurrentQueue<(string InstitutionId, string ErrorCode, bool MovedToDlq)> FailedRecords { get; } = new();

		public WorkerMetricCapture()
		{
			Metrics = new ScholarPayMetrics(_meterFactory);

			_listener.InstrumentPublished = (instrument, listener) =>
			{
				if (_meterFactory.Owns(instrument.Meter)
					&& (instrument.Name == ScholarPayMetrics.PaymentsSucceededMetric
						|| instrument.Name == ScholarPayMetrics.PaymentsFailedMetric))
				{
					listener.EnableMeasurementEvents(instrument);
				}
			};
			_listener.SetMeasurementEventCallback<long>((instrument, _, tags, _) =>
			{
				var dict = new Dictionary<string, object?>(StringComparer.Ordinal);
				foreach (var tag in tags)
				{
					dict[tag.Key] = tag.Value;
				}

				if (instrument.Name == ScholarPayMetrics.PaymentsSucceededMetric
					&& dict.TryGetValue("institution.id", out var inst)
					&& inst is string instId)
				{
					SucceededInstitutions.Enqueue(instId);
				}
				else if (instrument.Name == ScholarPayMetrics.PaymentsFailedMetric)
				{
					FailedRecords.Enqueue((
						dict["institution.id"]?.ToString() ?? string.Empty,
						dict["error.code"]?.ToString() ?? string.Empty,
						dict["payment.dlq"] is true));
				}
			});
			_listener.Start();
		}

		public void Dispose()
		{
			_listener.Dispose();
			Metrics.Dispose();
			_meterFactory.Dispose();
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
}
