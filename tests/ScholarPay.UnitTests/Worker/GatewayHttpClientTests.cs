using System.Collections.Concurrent;
using System.Diagnostics.Metrics;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http.Resilience;
using Microsoft.Extensions.Logging.Abstractions;
using Polly;
using Polly.CircuitBreaker;
using Polly.Timeout;
using ScholarPay.Payments.Worker.Services;
using ScholarPay.Payments.Worker.Services.Abstractions;
using ScholarPay.Shared.Contracts;
using ScholarPay.Shared.Observability;
using Xunit;

namespace ScholarPay.UnitTests.Worker;

[Trait("Category", "Unit")]
public sealed class GatewayHttpClientTests
{
	private static readonly Uri BaseAddress = new("http://gateway.test/");

	[Fact]
	public async Task AuthorizeChargeAsync_NullRequest_ThrowsArgumentNullException()
	{
		using var metricScope = new MetricCaptureScope();
		using var handler = new DelegateHttpMessageHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)));
		using var httpClient = new HttpClient(handler) { BaseAddress = BaseAddress };
		var sut = new GatewayHttpClient(httpClient, metricScope.Metrics, NullLogger<GatewayHttpClient>.Instance);

		var action = () => sut.AuthorizeChargeAsync(null!);

		await action.Should().ThrowAsync<ArgumentNullException>();
	}

	[Theory]
	[InlineData("PAY-001", 84_450L, CurrencyCodes.Usd, "tok_card_demo4242", "GW-001")]
	[InlineData("PAY-002", 157_125L, CurrencyCodes.Usd, "tok_ach_demo9911", "GW-002")]
	[InlineData("PAY-003", 1L, "CAD", "tok_card_mincent1", "GW-003")]
	public async Task AuthorizeChargeAsync_SuccessResponse_DeserializesResponseAndRecordsAuthorizedMetric(
		string paymentId,
		long amountCents,
		string currency,
		string token,
		string gatewayTxId)
	{
		var expectedResponse = new GatewayChargeResponse(
			GatewayTransactionId: gatewayTxId,
			PaymentId: paymentId,
			AuthorizedAmountCents: amountCents,
			Status: "Authorized",
			AuthorizedAtUtc: new DateTimeOffset(2026, 12, 24, 12, 0, 0, TimeSpan.Zero));

		Uri? capturedUri = null;
		HttpMethod? capturedMethod = null;

		using var metricScope = new MetricCaptureScope();
		using var handler = new DelegateHttpMessageHandler((req, _) =>
		{
			capturedUri = req.RequestUri;
			capturedMethod = req.Method;
			return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
			{
				Content = JsonContent.Create(expectedResponse),
			});
		});
		using var httpClient = new HttpClient(handler) { BaseAddress = BaseAddress };
		var sut = new GatewayHttpClient(httpClient, metricScope.Metrics, NullLogger<GatewayHttpClient>.Instance);

		var response = await sut.AuthorizeChargeAsync(MakeChargeRequest(paymentId, amountCents, currency, token));

		capturedMethod.Should().Be(HttpMethod.Post);
		capturedUri.Should().Be(new Uri(BaseAddress, "api/charges"));
		response.Should().Be(expectedResponse);
		metricScope.GatewayOutcomes.Should().ContainSingle().Which.Should().Be("authorized");
	}

	[Theory]
	[InlineData(HttpStatusCode.BadRequest, "GATEWAY_400", "Invalid token")]
	[InlineData(HttpStatusCode.Unauthorized, "GATEWAY_401", "Unauthorized")]
	[InlineData(HttpStatusCode.RequestTimeout, "GATEWAY_408", "Request timeout")]
	[InlineData(HttpStatusCode.TooManyRequests, "GATEWAY_429", "Rate limited")]
	[InlineData(HttpStatusCode.InternalServerError, "GATEWAY_500", "Processor error")]
	[InlineData(HttpStatusCode.BadGateway, "GATEWAY_502", "Bad gateway")]
	[InlineData(HttpStatusCode.ServiceUnavailable, "GATEWAY_503", "Chaos 503 outage")]
	[InlineData(HttpStatusCode.GatewayTimeout, "GATEWAY_504", "Gateway timeout")]
	public async Task AuthorizeChargeAsync_NonSuccessHttpStatus_ThrowsGatewayChargeExceptionAndRecordsMetric(
		HttpStatusCode statusCode,
		string expectedErrorCode,
		string responseBody)
	{
		using var metricScope = new MetricCaptureScope();
		using var handler = new DelegateHttpMessageHandler((_, _) =>
			Task.FromResult(new HttpResponseMessage(statusCode)
			{
				Content = new StringContent(responseBody, Encoding.UTF8, "application/json"),
			}));
		using var httpClient = new HttpClient(handler) { BaseAddress = BaseAddress };
		var sut = new GatewayHttpClient(httpClient, metricScope.Metrics, NullLogger<GatewayHttpClient>.Instance);

		var action = () => sut.AuthorizeChargeAsync(MakeChargeRequest("PAY-ERR01"));

		var thrown = await action.Should().ThrowAsync<GatewayChargeException>();
		thrown.Which.StatusCode.Should().Be(statusCode);
		thrown.Which.ErrorCode.Should().Be(expectedErrorCode);
		thrown.Which.Message.Should().Contain(responseBody);
		metricScope.GatewayOutcomes.Should().ContainSingle().Which.Should().Be(expectedErrorCode);
	}

	[Fact]
	public async Task AuthorizeChargeAsync_NullJsonBody_ThrowsGatewayEmptyBodyException()
	{
		using var metricScope = new MetricCaptureScope();
		using var handler = new DelegateHttpMessageHandler((_, _) =>
			Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
			{
				Content = new StringContent("null", Encoding.UTF8, "application/json"),
			}));
		using var httpClient = new HttpClient(handler) { BaseAddress = BaseAddress };
		var sut = new GatewayHttpClient(httpClient, metricScope.Metrics, NullLogger<GatewayHttpClient>.Instance);

		var action = () => sut.AuthorizeChargeAsync(MakeChargeRequest("PAY-NULL"));

		var thrown = await action.Should().ThrowAsync<GatewayChargeException>();
		thrown.Which.StatusCode.Should().Be(HttpStatusCode.BadGateway);
		thrown.Which.ErrorCode.Should().Be("GATEWAY_EMPTY_BODY");
	}

	public static TheoryData<Exception, string> TransportExceptionTelemetryCases() =>
		new()
		{
			{ new HttpRequestException("Connection refused"), "network_error" },
			{ new TimeoutRejectedException("Attempt timed out"), "timeout" },
			{ new BrokenCircuitException("Circuit open"), "circuit_open" },
			{ new InvalidOperationException("Unexpected transport failure"), "transport_error" },
		};

	[Theory]
	[MemberData(nameof(TransportExceptionTelemetryCases))]
	public async Task AuthorizeChargeAsync_TransportException_RecordsOutageDurationMetricAndRethrows(
		Exception simulatedException,
		string expectedOutcomeTag)
	{
		using var metricScope = new MetricCaptureScope();
		using var handler = new DelegateHttpMessageHandler((_, _) => Task.FromException<HttpResponseMessage>(simulatedException));
		using var httpClient = new HttpClient(handler) { BaseAddress = BaseAddress };
		var sut = new GatewayHttpClient(httpClient, metricScope.Metrics, NullLogger<GatewayHttpClient>.Instance);

		var action = () => sut.AuthorizeChargeAsync(MakeChargeRequest("PAY-OUTAGE"));

		await action.Should().ThrowAsync<Exception>()
			.Where(ex => ReferenceEquals(ex, simulatedException));
		metricScope.GatewayOutcomes.Should().ContainSingle().Which.Should().Be(expectedOutcomeTag);
	}

	[Theory]
	[InlineData(null, null, GatewayClientOptions.DefaultBaseUrl)]
	[InlineData("http://gateway-config:5003", null, "http://gateway-config:5003")]
	[InlineData("http://gateway-config:5003", "   ", "http://gateway-config:5003")]
	[InlineData("http://gateway-config:5003", "http://gateway-env:6003", "http://gateway-env:6003")]
	public async Task AddGatewayHttpClient_ConfigurationCombinations_ResolvesExpectedBaseUrl(
		string? configBaseUrl,
		string? envOverrideUrl,
		string expectedBaseUrl)
	{
		var values = new Dictionary<string, string?>();
		if (configBaseUrl is not null)
		{
			values["Gateway:BaseUrl"] = configBaseUrl;
		}

		if (envOverrideUrl is not null)
		{
			values["GATEWAY_BASE_URL"] = envOverrideUrl;
		}

		var config = new ConfigurationBuilder().AddInMemoryCollection(values).Build();
		var services = new ServiceCollection();
		services.AddLogging();
		services.AddMetrics();
		services.AddSingleton<ScholarPayMetrics>();
		services.AddGatewayHttpClient(config);

		await using var provider = services.BuildServiceProvider();
		var options = provider.GetRequiredService<GatewayClientOptions>();

		options.BaseUrl.Should().Be(expectedBaseUrl);
	}

	[Theory]
	[InlineData(true, false)]
	[InlineData(false, true)]
	public void AddGatewayHttpClient_NullArguments_ThrowsArgumentNullException(
		bool passNullServices,
		bool passNullConfiguration)
	{
		var services = passNullServices ? null : new ServiceCollection();
		var config = passNullConfiguration ? null : new ConfigurationBuilder().Build();

		var action = () => GatewayClientServiceCollectionExtensions.AddGatewayHttpClient(services!, config!);

		action.Should().Throw<ArgumentNullException>();
	}

	public static TheoryData<string, object[], bool, int> PollyRetryPipelineCases() =>
		new()
		{
			// Transient failures recover cleanly within MaxRetryAttempts (3 retries = 4 total attempts)
			{ "single-503-recovers", [HttpStatusCode.ServiceUnavailable, HttpStatusCode.OK], true, 2 },
			{ "double-503-recovers", [HttpStatusCode.ServiceUnavailable, HttpStatusCode.ServiceUnavailable, HttpStatusCode.OK], true, 3 },
			{ "triple-503-recovers-on-final-attempt", [HttpStatusCode.ServiceUnavailable, HttpStatusCode.ServiceUnavailable, HttpStatusCode.ServiceUnavailable, HttpStatusCode.OK], true, 4 },
			{ "mixed-500-503-recovers", [HttpStatusCode.InternalServerError, HttpStatusCode.ServiceUnavailable, HttpStatusCode.OK], true, 3 },
			{ "network-blip-recovers", [new HttpRequestException("Reset by peer"), HttpStatusCode.OK], true, 2 },

			// Non-transient 4xx errors fail fast with ZERO wasted retries
			{ "bad-request-400-no-retry", [HttpStatusCode.BadRequest], false, 1 },
			{ "not-found-404-no-retry", [HttpStatusCode.NotFound], false, 1 },
		};

	[Theory]
	[MemberData(nameof(PollyRetryPipelineCases))]
	public async Task AddGatewayHttpClient_PollyRetryPipeline_RetriesTransientAndFailsFastOnClientErrors(
		string scenarioName,
		object[] sequence,
		bool expectSuccess,
		int expectedCallCount)
	{
		var callCount = 0;
		using var handler = new DelegateHttpMessageHandler((_, _) =>
		{
			var stepIndex = Math.Min(Interlocked.Increment(ref callCount) - 1, sequence.Length - 1);
			var outcome = sequence[stepIndex];
			if (outcome is Exception ex)
			{
				return Task.FromException<HttpResponseMessage>(ex);
			}

			var status = (HttpStatusCode)outcome;
			if (status == HttpStatusCode.OK)
			{
				var okPayload = new GatewayChargeResponse(
					GatewayTransactionId: "GW-POLLY01",
					PaymentId: "PAY-POLLY01",
					AuthorizedAmountCents: 84_450,
					Status: "Authorized",
					AuthorizedAtUtc: DateTimeOffset.UtcNow);
				return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
				{
					Content = JsonContent.Create(okPayload),
				});
			}

			return Task.FromResult(new HttpResponseMessage(status)
			{
				Content = new StringContent($"status-{(int)status}"),
			});
		});

		await using var provider = BuildResilientClientProvider(handler);
		var client = provider.GetRequiredService<IGatewayClient>();

		if (expectSuccess)
		{
			var result = await client.AuthorizeChargeAsync(MakeChargeRequest("PAY-POLLY01"));
			result.GatewayTransactionId.Should().Be("GW-POLLY01", scenarioName);
		}
		else
		{
			var action = () => client.AuthorizeChargeAsync(MakeChargeRequest("PAY-POLLY01"));
			await action.Should().ThrowAsync<GatewayChargeException>(scenarioName);
		}

		callCount.Should().Be(expectedCallCount, scenarioName);
	}

	[Fact]
	public async Task AddGatewayHttpClient_PollyCircuitBreaker_OpensAfterSustained503AndBlocksDownstreamCalls()
	{
		var callCount = 0;
		using var metricScope = new MetricCaptureScope();
		using var handler = new DelegateHttpMessageHandler((_, _) =>
		{
			Interlocked.Increment(ref callCount);
			return Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)
			{
				Content = new StringContent("Outage"),
			});
		});

		await using var provider = BuildResilientClientProvider(
			handler,
			overrideMetrics: metricScope.Metrics,
			maxRetryAttempts: 1,
			circuitBreakerMinimumThroughput: 2);
		var client = provider.GetRequiredService<IGatewayClient>();

		// Drive enough 503 responses through the circuit breaker to open it.
		for (var i = 0; i < 3; i++)
		{
			try
			{
				await client.AuthorizeChargeAsync(MakeChargeRequest($"PAY-CB-{i}"));
			}
			catch (GatewayChargeException)
			{
				// Expected before circuit opens.
			}
			catch (BrokenCircuitException)
			{
				break;
			}
		}

		var callsBeforeOpenCheck = callCount;

		// Subsequent call must short-circuit immediately with ZERO downstream handler invocations.
		var openCallAction = () => client.AuthorizeChargeAsync(MakeChargeRequest("PAY-CB-OPEN"));

		await openCallAction.Should().ThrowAsync<BrokenCircuitException>();
		callCount.Should().Be(callsBeforeOpenCheck, "open circuit must not invoke downstream gateway");
		metricScope.GatewayOutcomes.Should().Contain("circuit_open");
	}

	[Fact]
	public async Task AddGatewayHttpClient_PollyAttemptTimeout_AbortsSlowGatewayAndRecordsTimeoutMetric()
	{
		using var metricScope = new MetricCaptureScope();
		using var handler = new DelegateHttpMessageHandler(async (_, ct) =>
		{
			await Task.Delay(TimeSpan.FromSeconds(5), ct);
			return new HttpResponseMessage(HttpStatusCode.OK);
		});

		await using var provider = BuildResilientClientProvider(
			handler,
			overrideMetrics: metricScope.Metrics,
			maxRetryAttempts: 1,
			attemptTimeoutMs: 60,
			totalTimeoutMs: 250);
		var client = provider.GetRequiredService<IGatewayClient>();

		var action = () => client.AuthorizeChargeAsync(MakeChargeRequest("PAY-SLOW"));

		await action.Should().ThrowAsync<TimeoutRejectedException>();
		metricScope.GatewayOutcomes.Should().Contain("timeout");
	}

	private static ServiceProvider BuildResilientClientProvider(
		HttpMessageHandler primaryHandler,
		ScholarPayMetrics? overrideMetrics = null,
		int? maxRetryAttempts = null,
		int? circuitBreakerMinimumThroughput = null,
		int attemptTimeoutMs = 1_000,
		int totalTimeoutMs = 5_000)
	{
		var config = new ConfigurationBuilder().Build();
		var services = new ServiceCollection();
		services.AddLogging();
		services.AddMetrics();

		if (overrideMetrics is not null)
		{
			services.AddSingleton(overrideMetrics);
		}
		else
		{
			services.AddSingleton<ScholarPayMetrics>();
		}

		services.AddGatewayHttpClient(config);
		services.ConfigureHttpClientDefaults(http =>
			http.ConfigurePrimaryHttpMessageHandler(() => primaryHandler));

		services.PostConfigureAll<HttpStandardResilienceOptions>(options =>
		{
			options.Retry.Delay = TimeSpan.FromMilliseconds(5);
			options.Retry.UseJitter = false;
			options.Retry.BackoffType = DelayBackoffType.Constant;
			if (maxRetryAttempts.HasValue)
			{
				options.Retry.MaxRetryAttempts = maxRetryAttempts.Value;
			}

			options.AttemptTimeout.Timeout = TimeSpan.FromMilliseconds(attemptTimeoutMs);
			options.TotalRequestTimeout.Timeout = TimeSpan.FromMilliseconds(totalTimeoutMs);
			options.CircuitBreaker.SamplingDuration = TimeSpan.FromSeconds(5);
			options.CircuitBreaker.BreakDuration = TimeSpan.FromSeconds(10);
			if (circuitBreakerMinimumThroughput.HasValue)
			{
				options.CircuitBreaker.MinimumThroughput = circuitBreakerMinimumThroughput.Value;
			}
		});

		return services.BuildServiceProvider();
	}

	private static GatewayChargeRequest MakeChargeRequest(
		string paymentId,
		long amountCents = 84_450,
		string currency = CurrencyCodes.Usd,
		string token = "tok_card_demo4242") =>
		new(
			PaymentId: paymentId,
			EnrollmentId: "ENR-001",
			InstallmentNumber: 1,
			InstitutionId: "INST-K12-LINCOLN",
			AmountCents: amountCents,
			Currency: currency,
			PaymentMethodToken: token,
			IdempotencyKey: $"idem-{paymentId}");

	private sealed class DelegateHttpMessageHandler(
		Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> handler) : HttpMessageHandler
	{
		protected override Task<HttpResponseMessage> SendAsync(
			HttpRequestMessage request,
			CancellationToken cancellationToken) =>
			handler(request, cancellationToken);
	}

	private sealed class MetricCaptureScope : IDisposable
	{
		private readonly TestMeterFactory _meterFactory = new();
		private readonly MeterListener _listener = new();

		public ScholarPayMetrics Metrics { get; }
		public ConcurrentQueue<string> GatewayOutcomes { get; } = new();

		public MetricCaptureScope()
		{
			Metrics = new ScholarPayMetrics(_meterFactory);

			_listener.InstrumentPublished = (instrument, listener) =>
			{
				if (_meterFactory.Owns(instrument.Meter)
					&& instrument.Name == ScholarPayMetrics.GatewayDurationMsMetric)
				{
					listener.EnableMeasurementEvents(instrument);
				}
			};
			_listener.SetMeasurementEventCallback<double>((_, _, tags, _) =>
			{
				foreach (var tag in tags)
				{
					if (tag.Key == "gateway.outcome" && tag.Value is string outcome)
					{
						GatewayOutcomes.Enqueue(outcome);
					}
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
