using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.Time.Testing;
using ScholarPay.Ops.Mcp.Domain;
using ScholarPay.Ops.Mcp.Services;
using ScholarPay.Ops.Mcp.Services.Abstractions;
using ScholarPay.Shared.Chaos;
using Xunit;

namespace ScholarPay.UnitTests.OpsMcp;

[Trait("Category", "OpsMcp")]
public sealed class OpsApiClientsTests
{
	private static readonly Uri BaseUri = new("http://localhost:5002/");
	private static readonly JsonSerializerOptions WebJsonOptions = new(JsonSerializerDefaults.Web);

	[Fact]
	public async Task DemoTokenProvider_CachesAdminTokenWithinTtl_AndRefreshesAfterExpiryOrInvalidation()
	{
		var fakeTime = new FakeTimeProvider(new DateTimeOffset(2026, 6, 1, 12, 0, 0, TimeSpan.Zero));
		var callCount = 0;

		using var handler = new StubHttpMessageHandler(async (request, ct) =>
		{
			callCount++;
			request.Method.Should().Be(HttpMethod.Post);
			request.RequestUri!.AbsolutePath.Should().Be("/api/auth/demo-token");
			var body = await request.Content!.ReadAsStringAsync(ct);
			body.Should().Contain("\"role\":\"Admin\"");

			return JsonResponse(HttpStatusCode.OK, new { token = $"demo-jwt-{callCount}" });
		});

		using var provider = new DemoTokenProvider(new StubHttpClientFactory(handler), fakeTime);

		var first = await provider.GetAdminTokenAsync();
		var second = await provider.GetAdminTokenAsync();

		first.Should().Be("demo-jwt-1");
		second.Should().Be("demo-jwt-1");
		callCount.Should().Be(1);

		// Advance past 30-minute cache window -> refreshes token.
		fakeTime.Advance(TimeSpan.FromMinutes(31));
		var refreshed = await provider.GetAdminTokenAsync();
		refreshed.Should().Be("demo-jwt-2");
		callCount.Should().Be(2);

		// Explicit invalidation forces refresh immediately.
		provider.Invalidate();
		var afterInvalidate = await provider.GetAdminTokenAsync();
		afterInvalidate.Should().Be("demo-jwt-3");
		callCount.Should().Be(3);
	}

	[Theory]
	[InlineData(HttpStatusCode.BadRequest, "{\"error\":\"Invalid role\"}", "Invalid role")]
	[InlineData(HttpStatusCode.InternalServerError, "{\"title\":\"Server fault\"}", "Server fault")]
	public async Task DemoTokenProvider_UpstreamError_ThrowsOpsApiException(
		HttpStatusCode statusCode,
		string responseJson,
		string expectedSnippet)
	{
		using var handler = new StubHttpMessageHandler((_, _) =>
			Task.FromResult(new HttpResponseMessage(statusCode)
			{
				Content = new StringContent(responseJson, Encoding.UTF8, "application/json"),
			}));

		using var provider = new DemoTokenProvider(
			new StubHttpClientFactory(handler),
			new FakeTimeProvider());

		var act = () => provider.GetAdminTokenAsync();
		var ex = await act.Should().ThrowAsync<OpsApiException>();
		ex.Which.StatusCode.Should().Be(statusCode);
		ex.Which.Message.Should().Contain(expectedSnippet);
	}

	[Fact]
	public async Task DemoTokenProvider_EmptyTokenPayload_ThrowsBadGatewayOpsApiException()
	{
		using var handler = new StubHttpMessageHandler((_, _) =>
			Task.FromResult(JsonResponse(HttpStatusCode.OK, new { token = "   " })));

		using var provider = new DemoTokenProvider(
			new StubHttpClientFactory(handler),
			new FakeTimeProvider());

		var act = () => provider.GetAdminTokenAsync();
		var ex = await act.Should().ThrowAsync<OpsApiException>();
		ex.Which.StatusCode.Should().Be(HttpStatusCode.BadGateway);
	}

	[Fact]
	public async Task DemoTokenAuthHandler_UnauthorizedOnGet_InvalidatesAndRetriesOnceWithFreshToken()
	{
		var fakeProvider = new FakeDemoTokenProvider("stale-token", "fresh-token");
		var observedHeaders = new List<string?>();

		using var inner = new StubHttpMessageHandler((request, _) =>
		{
			observedHeaders.Add(request.Headers.Authorization?.ToString());
			var status = observedHeaders.Count == 1
				? HttpStatusCode.Unauthorized
				: HttpStatusCode.OK;
			return Task.FromResult(new HttpResponseMessage(status));
		});

		using var authHandler = new DemoTokenAuthHandler(fakeProvider) { InnerHandler = inner };
		using var client = new HttpClient(authHandler) { BaseAddress = BaseUri };

		using var response = await client.GetAsync(new Uri("api/reconciliation/summary", UriKind.Relative));

		response.StatusCode.Should().Be(HttpStatusCode.OK);
		fakeProvider.InvalidateCount.Should().Be(1);
		observedHeaders.Should().Equal("Bearer stale-token", "Bearer fresh-token");
	}

	[Fact]
	public async Task DemoTokenAuthHandler_UnauthorizedOnPost_InvalidatesWithoutRetryingNonIdempotentWrite()
	{
		var fakeProvider = new FakeDemoTokenProvider("stale-token", "fresh-token");
		var callCount = 0;

		using var inner = new StubHttpMessageHandler((_, _) =>
		{
			callCount++;
			return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized));
		});

		using var authHandler = new DemoTokenAuthHandler(fakeProvider) { InnerHandler = inner };
		using var client = new HttpClient(authHandler) { BaseAddress = BaseUri };

		using var response = await client.PostAsync(
			new Uri("api/reconciliation/sweep", UriKind.Relative),
			JsonContent.Create(new { gracePeriodSeconds = 0 }));

		response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
		fakeProvider.InvalidateCount.Should().Be(1);
		callCount.Should().Be(1);
	}

	[Theory]
	[InlineData(null, null, null, "/api/reconciliation/exceptions")]
	[InlineData("Open", null, null, "/api/reconciliation/exceptions?status=Open")]
	[InlineData("Open", "AMOUNT_MISMATCH", "PAY-1234", "/api/reconciliation/exceptions?status=Open&exceptionType=AMOUNT_MISMATCH&paymentId=PAY-1234")]
	public async Task ReconciliationOpsClient_GetExceptionsAsync_BuildsExpectedFilterQuery(
		string? status,
		string? exceptionType,
		string? paymentId,
		string expectedPathAndQuery)
	{
		string? capturedPathAndQuery = null;
		using var handler = new StubHttpMessageHandler((request, _) =>
		{
			capturedPathAndQuery = request.RequestUri!.PathAndQuery;
			return Task.FromResult(JsonResponse(HttpStatusCode.OK, Array.Empty<ReconciliationExceptionDto>()));
		});

		using var httpClient = new HttpClient(handler) { BaseAddress = BaseUri };
		var client = new ReconciliationOpsClient(httpClient);

		var items = await client.GetExceptionsAsync(status, exceptionType, paymentId);

		items.Should().BeEmpty();
		capturedPathAndQuery.Should().Be(expectedPathAndQuery);
	}

	[Fact]
	public async Task ReconciliationOpsClient_GetExceptionByIdAsync_ReturnsNullOnNotFound()
	{
		using var handler = new StubHttpMessageHandler((_, _) =>
			Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound)));

		using var httpClient = new HttpClient(handler) { BaseAddress = BaseUri };
		var client = new ReconciliationOpsClient(httpClient);

		var result = await client.GetExceptionByIdAsync("EXC-MISSING");
		result.Should().BeNull();
	}

	[Theory]
	[InlineData("resolve", HttpStatusCode.OK)]
	[InlineData("dismiss", HttpStatusCode.OK)]
	[InlineData("replay", HttpStatusCode.Accepted)]
	public async Task ReconciliationOpsClient_TriageActions_PostToExpectedEndpointAndReturnRecord(
		string action,
		HttpStatusCode responseStatus)
	{
		string? capturedPath = null;
		string? capturedBody = null;
		var sampleException = MakeException("EXC-1001", action == "replay" ? "Replayed" : "Resolved");

		using var handler = new StubHttpMessageHandler(async (request, ct) =>
		{
			request.Method.Should().Be(HttpMethod.Post);
			capturedPath = request.RequestUri!.AbsolutePath;
			capturedBody = await request.Content!.ReadAsStringAsync(ct);
			return JsonResponse(responseStatus, sampleException);
		});

		using var httpClient = new HttpClient(handler) { BaseAddress = BaseUri };
		var client = new ReconciliationOpsClient(httpClient);

		var updated = action switch
		{
			"resolve" => await client.ResolveExceptionAsync("EXC-1001", "MANUAL_MATCH", "Verified."),
			"dismiss" => await client.DismissExceptionAsync("EXC-1001", "FALSE_POSITIVE", "Verified."),
			_ => await client.ReplayExceptionAsync("EXC-1001", "REPLAY_OUTAGE", "Verified."),
		};

		capturedPath.Should().Be($"/api/reconciliation/exceptions/EXC-1001/{action}");
		capturedBody.Should().Contain("Verified.");
		updated.Id.Should().Be("EXC-1001");
	}

	[Fact]
	public async Task ReconciliationOpsClient_SweepAuditAndChaos_UseDocumentedRoutesAndClampLimits()
	{
		var visitedRoutes = new List<string>();
		var summary = new ReconciliationSummaryDto(
			TotalLedgerEntries: 2,
			TotalGatewaySettlements: 2,
			MatchedCount: 2,
			OpenExceptionCount: 0,
			ResolvedExceptionCount: 1,
			TotalExpectedCents: 168900,
			TotalSettledCents: 168900,
			NetDriftCents: 0,
			OpenByType: new Dictionary<string, int>());

		using var handler = new StubHttpMessageHandler((request, _) =>
		{
			visitedRoutes.Add($"{request.Method} {request.RequestUri!.PathAndQuery}");
			return request.RequestUri!.AbsolutePath switch
			{
				"/api/reconciliation/summary" => Task.FromResult(JsonResponse(HttpStatusCode.OK, summary)),
				"/api/reconciliation/sweep" => Task.FromResult(
					JsonResponse(HttpStatusCode.OK, new ReconciliationSweepResultDto(1, 0, summary))),
				"/api/audit" => Task.FromResult(JsonResponse(HttpStatusCode.OK, Array.Empty<AuditEntryDto>())),
				"/api/admin/chaos" or "/api/admin/chaos/reset" =>
					Task.FromResult(JsonResponse(HttpStatusCode.OK, new ChaosSettings())),
				_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound)),
			};
		});

		using var httpClient = new HttpClient(handler) { BaseAddress = BaseUri };
		var client = new ReconciliationOpsClient(httpClient);

		(await client.GetSummaryAsync()).MatchedCount.Should().Be(2);
		(await client.RunSweepAsync(0)).NewlyRaisedCount.Should().Be(1);
		(await client.GetAuditEntriesAsync("PAY-77", limit: 999)).Should().BeEmpty();
		(await client.GetChaosSettingsAsync()).GatewayFailureRatePercent.Should().Be(0);
		(await client.UpdateChaosSettingsAsync(new ChaosSettings { AmountDriftCents = 500 })).Should().NotBeNull();
		(await client.ResetChaosSettingsAsync()).GatewayFailureRatePercent.Should().Be(0);

		visitedRoutes.Should().ContainInOrder(
			"GET /api/reconciliation/summary",
			"POST /api/reconciliation/sweep",
			"GET /api/audit?limit=50&paymentId=PAY-77",
			"GET /api/admin/chaos",
			"PUT /api/admin/chaos",
			"POST /api/admin/chaos/reset");
	}

	[Theory]
	[InlineData(HttpStatusCode.Conflict, "{\"title\":\"Invalid transition\",\"detail\":\"Already resolved\"}", "Already resolved")]
	[InlineData(HttpStatusCode.BadGateway, "{\"title\":\"Gateway unavailable\"}", "Gateway unavailable")]
	[InlineData(HttpStatusCode.InternalServerError, "plain text failure", "plain text failure")]
	public async Task ReconciliationOpsClient_UpstreamErrors_ThrowStructuredOpsApiException(
		HttpStatusCode statusCode,
		string body,
		string expectedDetail)
	{
		using var handler = new StubHttpMessageHandler((_, _) =>
			Task.FromResult(new HttpResponseMessage(statusCode)
			{
				Content = new StringContent(body, Encoding.UTF8, "application/problem+json"),
			}));

		using var httpClient = new HttpClient(handler) { BaseAddress = BaseUri };
		var client = new ReconciliationOpsClient(httpClient);

		var act = () => client.GetSummaryAsync();
		var ex = await act.Should().ThrowAsync<OpsApiException>();
		ex.Which.StatusCode.Should().Be(statusCode);
		ex.Which.Message.Should().Contain(expectedDetail);
	}

	[Fact]
	public async Task BillingOpsClient_EnrollmentsAndPayments_HandleSuccessAndNotFound()
	{
		var visitedRoutes = new List<string>();

		using var handler = new StubHttpMessageHandler((request, _) =>
		{
			visitedRoutes.Add($"{request.Method} {request.RequestUri!.PathAndQuery}");
			return request.RequestUri!.AbsolutePath switch
			{
				"/api/enrollments" => Task.FromResult(JsonResponse(HttpStatusCode.OK, Array.Empty<EnrollmentDto>())),
				"/api/payments" => Task.FromResult(JsonResponse(HttpStatusCode.OK, Array.Empty<PaymentRecordDto>())),
				"/api/payments/PAY-MISSING" => Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound)),
				"/api/payments/PAY-001" => Task.FromResult(JsonResponse(HttpStatusCode.OK, MakePayment("PAY-001"))),
				_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound)),
			};
		});

		using var httpClient = new HttpClient(handler) { BaseAddress = new Uri("http://localhost:5001/") };
		var client = new BillingOpsClient(httpClient);

		(await client.GetEnrollmentsAsync()).Should().BeEmpty();
		(await client.GetPaymentsAsync("ENR-001")).Should().BeEmpty();
		(await client.GetPaymentByIdAsync("PAY-MISSING")).Should().BeNull();
		var payment = await client.GetPaymentByIdAsync("PAY-001");

		payment.Should().NotBeNull();
		payment!.AmountCents.Should().Be(84450);
		visitedRoutes.Should().ContainInOrder(
			"GET /api/enrollments",
			"GET /api/payments?enrollmentId=ENR-001",
			"GET /api/payments/PAY-MISSING",
			"GET /api/payments/PAY-001");
	}

	private static HttpResponseMessage JsonResponse<T>(HttpStatusCode statusCode, T body) =>
		new(statusCode)
		{
			Content = new StringContent(
				JsonSerializer.Serialize(body, WebJsonOptions),
				Encoding.UTF8,
				"application/json"),
		};

	private static ReconciliationExceptionDto MakeException(string id, string status) =>
		new(
			Id: id,
			DeduplicationKey: $"MISSING_SETTLEMENT:PAY-001",
			ExceptionType: "MISSING_SETTLEMENT",
			Severity: "High",
			Status: status,
			PaymentId: "PAY-001",
			InstitutionId: "INST-K12-LINCOLN",
			ExpectedAmountCents: 84450,
			SettledAmountCents: null,
			DriftAmountCents: -84450,
			Currency: "USD",
			GatewayTransactionId: "GW-1",
			WebhookIds: [],
			Summary: "Missing settlement webhook.",
			InternalSnapshotJson: "{}",
			GatewaySnapshotJson: null,
			TraceId: "7206c868f52b07eb980312e78da5ae55",
			RaisedAtUtc: DateTimeOffset.UtcNow);

	private static PaymentRecordDto MakePayment(string id) =>
		new(
			Id: id,
			EnrollmentId: "ENR-001",
			InstallmentNumber: 1,
			InstitutionId: "INST-K12-LINCOLN",
			PayerId: "fam-001",
			AmountCents: 84450,
			Currency: "USD",
			PaymentMethodToken: "tok_card_demo4242",
			PaymentMethodLast4: "4242",
			IdempotencyKey: "idem-001",
			Status: "Settled",
			TraceId: "7206c868f52b07eb980312e78da5ae55",
			CreatedAtUtc: DateTimeOffset.UtcNow,
			UpdatedAtUtc: DateTimeOffset.UtcNow);

	private sealed class StubHttpMessageHandler(
		Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> responder) : HttpMessageHandler
	{
		protected override Task<HttpResponseMessage> SendAsync(
			HttpRequestMessage request,
			CancellationToken cancellationToken) => responder(request, cancellationToken);
	}

	private sealed class StubHttpClientFactory(HttpMessageHandler handler) : IHttpClientFactory
	{
		public HttpClient CreateClient(string name) =>
			new(handler, disposeHandler: false) { BaseAddress = new Uri("http://localhost:5001/") };
	}

	private sealed class FakeDemoTokenProvider(params string[] tokens) : IDemoTokenProvider
	{
		private int _index;

		public int InvalidateCount { get; private set; }

		public Task<string> GetAdminTokenAsync(CancellationToken cancellationToken = default)
		{
			var resolved = tokens[Math.Min(_index, tokens.Length - 1)];
			return Task.FromResult(resolved);
		}

		public void Invalidate()
		{
			InvalidateCount++;
			_index++;
		}
	}
}
