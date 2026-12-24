extern alias GatewayMockApp;

using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using ScholarPay.Shared;
using ScholarPay.Shared.Chaos;
using ScholarPay.Shared.Contracts;
using ScholarPay.Shared.Security;
using Xunit;
using GatewayProcessorService = GatewayMockApp::ScholarPay.Gateway.Mock.Services.GatewayProcessorService;

namespace ScholarPay.IntegrationTests;

[Trait("Category", "Integration")]
public sealed class GatewayMockApiTests
{
	private const string TestWebhookSecret = "GatewayMock-Integration-WebhookSecret-2026!";
	private const string TestWebhookUrl = "http://reconciliation.test/api/webhooks/settlement";
	private static readonly JsonSerializerOptions WebJsonOptions = new(JsonSerializerDefaults.Web);

	[Fact]
	public async Task GetHealth_Returns200WithGatewayMockServiceName()
	{
		using var env = CreateGatewayTestHost();

		var response = await env.Client.GetAsync(new Uri("/health", UriKind.Relative));

		response.StatusCode.Should().Be(HttpStatusCode.OK);
		var payload = await response.Content.ReadFromJsonAsync<HealthPayload>();
		payload.Should().NotBeNull();
		payload!.Status.Should().Be("healthy");
		payload.Service.Should().Be(ServiceNames.GatewayMock);
	}

	[Theory]
	// Valid updates
	[InlineData(0, 0, false, false, 0L, HttpStatusCode.OK)]
	[InlineData(50, 400, true, false, -250L, HttpStatusCode.OK)]
	[InlineData(100, 15_000, false, true, 100_000L, HttpStatusCode.OK)]
	// Invalid updates
	[InlineData(-1, 0, false, false, 0L, HttpStatusCode.BadRequest)]
	[InlineData(101, 0, false, false, 0L, HttpStatusCode.BadRequest)]
	[InlineData(0, -1, false, false, 0L, HttpStatusCode.BadRequest)]
	[InlineData(0, 15_001, false, false, 0L, HttpStatusCode.BadRequest)]
	[InlineData(0, 0, false, false, 100_001L, HttpStatusCode.BadRequest)]
	[InlineData(0, 0, false, false, -100_001L, HttpStatusCode.BadRequest)]
	public async Task ChaosEndpoints_PutGetAndReset_EnforceValidationAndRestoreDefaults(
		int failureRate,
		int latencyMs,
		bool duplicateWebhook,
		bool dropSettlement,
		long driftCents,
		HttpStatusCode expectedStatus)
	{
		using var env = CreateGatewayTestHost();

		var incoming = new ChaosSettings
		{
			GatewayFailureRatePercent = failureRate,
			GatewayLatencyMs = latencyMs,
			InjectDuplicateWebhook = duplicateWebhook,
			DropSettlementWebhook = dropSettlement,
			AmountDriftCents = driftCents,
			UpdatedBy = "adm-test",
		};

		var putResponse = await env.Client.PutAsJsonAsync(new Uri("/api/chaos", UriKind.Relative), incoming);
		putResponse.StatusCode.Should().Be(expectedStatus);

		if (expectedStatus == HttpStatusCode.OK)
		{
			var current = await env.Client.GetFromJsonAsync<ChaosSettings>(new Uri("/api/chaos", UriKind.Relative));
			current.Should().NotBeNull();
			current!.GatewayFailureRatePercent.Should().Be(failureRate);
			current.GatewayLatencyMs.Should().Be(latencyMs);
			current.InjectDuplicateWebhook.Should().Be(duplicateWebhook);
			current.DropSettlementWebhook.Should().Be(dropSettlement);
			current.AmountDriftCents.Should().Be(driftCents);

			var resetResponse = await env.Client.PostAsync(new Uri("/api/chaos/reset", UriKind.Relative), content: null);
			resetResponse.StatusCode.Should().Be(HttpStatusCode.OK);
			var reset = await resetResponse.Content.ReadFromJsonAsync<ChaosSettings>();
			reset!.GatewayFailureRatePercent.Should().Be(0);
			reset.GatewayLatencyMs.Should().Be(0);
			reset.InjectDuplicateWebhook.Should().BeFalse();
			reset.DropSettlementWebhook.Should().BeFalse();
			reset.AmountDriftCents.Should().Be(0);
		}
	}

	[Theory]
	// Normal: 200 OK + 1 valid HMAC webhook with exact amount
	[InlineData("normal-settlement", 0, false, false, 0L, HttpStatusCode.OK, 1, 84_450L)]
	// 100% 503 Chaos: 503 + 0 webhooks
	[InlineData("chaos-503-outage", 100, false, false, 0L, HttpStatusCode.ServiceUnavailable, 0, 0L)]
	// Dropped settlement: 200 OK + 0 webhooks
	[InlineData("chaos-drop-settlement", 0, false, true, 0L, HttpStatusCode.OK, 0, 0L)]
	// Duplicate webhook: 200 OK + 2 distinct signed webhooks
	[InlineData("chaos-duplicate-webhook", 0, true, false, 0L, HttpStatusCode.OK, 2, 84_450L)]
	// Negative amount drift: 200 OK + 1 signed webhook with drifted amount
	[InlineData("chaos-negative-drift", 0, false, false, -250L, HttpStatusCode.OK, 1, 84_200L)]
	// Positive amount drift: 200 OK + 1 signed webhook with drifted amount
	[InlineData("chaos-positive-drift", 0, false, false, 375L, HttpStatusCode.OK, 1, 84_825L)]
	public async Task AuthorizeCharge_ChaosModes_ReturnsExpectedStatusAndDeliversVerifiedHmacWebhooks(
		string scenarioName,
		int failureRate,
		bool duplicateWebhook,
		bool dropSettlement,
		long driftCents,
		HttpStatusCode expectedHttpStatus,
		int expectedWebhookCount,
		long expectedSettledCents)
	{
		using var env = CreateGatewayTestHost();

		var chaosUpdate = await env.Client.PutAsJsonAsync(
			new Uri("/api/chaos", UriKind.Relative),
			new ChaosSettings
			{
				GatewayFailureRatePercent = failureRate,
				InjectDuplicateWebhook = duplicateWebhook,
				DropSettlementWebhook = dropSettlement,
				AmountDriftCents = driftCents,
			});
		chaosUpdate.StatusCode.Should().Be(HttpStatusCode.OK, scenarioName);

		var chargeRequest = MakeChargeRequest("PAY-GW-01", 84_450, "tok_card_demo4242");
		var chargeResponse = await env.Client.PostAsJsonAsync(
			new Uri("/api/charges", UriKind.Relative),
			chargeRequest);

		chargeResponse.StatusCode.Should().Be(expectedHttpStatus, scenarioName);

		// Deterministically wait for tracked background webhook delivery (zero sleeps!).
		await env.Processor.WaitForPendingWebhooksAsync();

		env.CapturedWebhooks.Should().HaveCount(expectedWebhookCount, scenarioName);

		if (expectedHttpStatus == HttpStatusCode.OK)
		{
			var authorized = await chargeResponse.Content.ReadFromJsonAsync<GatewayChargeResponse>();
			authorized.Should().NotBeNull();
			authorized!.GatewayTransactionId.Should().StartWith(IdPrefixes.GatewayTransaction);
			authorized.AuthorizedAmountCents.Should().Be(84_450);

			if (expectedWebhookCount > 0)
			{
				var webhooks = env.CapturedWebhooks.ToArray();
				foreach (var captured in webhooks)
				{
					captured.RequestUri.Should().Be(new Uri(TestWebhookUrl));
					WebhookSigner.VerifySignature(captured.RawBody, captured.SignatureHeader, TestWebhookSecret)
						.Should().BeTrue($"webhook signature must verify cleanly in '{scenarioName}'");

					var parsed = JsonSerializer.Deserialize<GatewaySettlementWebhook>(captured.RawBody, WebJsonOptions);
					parsed.Should().NotBeNull();
					parsed!.PaymentId.Should().Be("PAY-GW-01");
					parsed.SettledAmountCents.Should().Be(expectedSettledCents);
					parsed.WebhookId.Should().StartWith(IdPrefixes.Webhook);
				}

				if (expectedWebhookCount == 2)
				{
					var parsedAll = webhooks
						.Select(w => JsonSerializer.Deserialize<GatewaySettlementWebhook>(w.RawBody, WebJsonOptions)!)
						.ToArray();
					parsedAll.Select(p => p.WebhookId).Should().OnlyHaveUniqueItems();
					parsedAll.Select(p => p.GatewayTransactionId).Should().OnlyHaveUniqueItems();
					parsedAll.Should().Contain(p => p.ProcessorNotes != null && p.ProcessorNotes.Contains("duplicate", StringComparison.OrdinalIgnoreCase));
				}
			}
		}
	}

	[Fact]
	public async Task AuthorizeCharge_ArtificialLatencyConfigured_DelaysChargeResponse()
	{
		using var env = CreateGatewayTestHost();

		var put = await env.Client.PutAsJsonAsync(
			new Uri("/api/chaos", UriKind.Relative),
			new ChaosSettings { GatewayLatencyMs = 150, DropSettlementWebhook = true });
		put.StatusCode.Should().Be(HttpStatusCode.OK);

		var startedAt = Stopwatch.GetTimestamp();
		var response = await env.Client.PostAsJsonAsync(
			new Uri("/api/charges", UriKind.Relative),
			MakeChargeRequest("PAY-LATENCY", 50_000, "tok_ach_demo9911"));
		var elapsedMs = Stopwatch.GetElapsedTime(startedAt).TotalMilliseconds;

		response.StatusCode.Should().Be(HttpStatusCode.OK);
		elapsedMs.Should().BeGreaterThanOrEqualTo(120);
	}

	[Theory]
	[InlineData("", 84_450L, "tok_card_demo4242")]
	[InlineData("   ", 84_450L, "tok_card_demo4242")]
	[InlineData("PAY-BAD1", 0L, "tok_card_demo4242")]
	[InlineData("PAY-BAD2", -500L, "tok_card_demo4242")]
	[InlineData("PAY-PAN1", 84_450L, "4111111111111111")]
	[InlineData("PAY-PAN2", 84_450L, "4111-1111-1111-4242")]
	[InlineData("PAY-BADT", 84_450L, "tok_wire_abc12345")]
	public async Task AuthorizeCharge_InvalidOrRawPanRequests_Return400AndDeliverZeroWebhooks(
		string paymentId,
		long amountCents,
		string tokenOrPan)
	{
		using var env = CreateGatewayTestHost();

		var response = await env.Client.PostAsJsonAsync(
			new Uri("/api/charges", UriKind.Relative),
			MakeChargeRequest(paymentId, amountCents, tokenOrPan));

		response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
		await env.Processor.WaitForPendingWebhooksAsync();
		env.CapturedWebhooks.Should().BeEmpty();
	}

	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	public async Task AuthorizeCharge_WebhookReceiverOutage_DoesNotFailChargeAuthorization(
		bool throwNetworkException)
	{
		using var env = CreateGatewayTestHost(webhookResponder: _ =>
		{
			if (throwNetworkException)
			{
				throw new HttpRequestException("Reconciliation receiver unreachable");
			}

			return new HttpResponseMessage(HttpStatusCode.InternalServerError);
		});

		var response = await env.Client.PostAsJsonAsync(
			new Uri("/api/charges", UriKind.Relative),
			MakeChargeRequest("PAY-WHKERR", 84_450, "tok_card_demo4242"));

		response.StatusCode.Should().Be(HttpStatusCode.OK);
		await env.Processor.WaitForPendingWebhooksAsync();
	}

	private static GatewayTestHost CreateGatewayTestHost(
		Func<HttpRequestMessage, HttpResponseMessage>? webhookResponder = null)
	{
		var captured = new ConcurrentQueue<CapturedWebhook>();
		var handler = new CapturingWebhookHandler(captured, webhookResponder);

		var factory = new WebApplicationFactory<GatewayMockApp::Program>().WithWebHostBuilder(builder =>
		{
			builder.UseSetting("Webhook:ReconciliationWebhookUrl", TestWebhookUrl);
			builder.UseSetting("Webhook:Secret", TestWebhookSecret);
			builder.UseSetting("Webhook:DeliveryDelayMs", "0");
			builder.ConfigureServices(services =>
			{
				services.AddHttpClient(GatewayProcessorService.WebhookClientName)
					.ConfigurePrimaryHttpMessageHandler(() => handler);
			});
		});

		var client = factory.CreateClient();
		var processor = factory.Services.GetRequiredService<GatewayProcessorService>();
		return new GatewayTestHost(factory, client, processor, captured, handler);
	}

	private static GatewayChargeRequest MakeChargeRequest(
		string paymentId,
		long amountCents,
		string token) =>
		new(
			PaymentId: paymentId,
			EnrollmentId: "ENR-001",
			InstallmentNumber: 1,
			InstitutionId: "INST-K12-LINCOLN",
			AmountCents: amountCents,
			Currency: CurrencyCodes.Usd,
			PaymentMethodToken: token,
			IdempotencyKey: $"idem-{paymentId}");

	private sealed record HealthPayload(string Status, string Service);

	private sealed record CapturedWebhook(Uri? RequestUri, string RawBody, string? SignatureHeader);

	private sealed class CapturingWebhookHandler(
		ConcurrentQueue<CapturedWebhook> captured,
		Func<HttpRequestMessage, HttpResponseMessage>? responder) : HttpMessageHandler
	{
		protected override async Task<HttpResponseMessage> SendAsync(
			HttpRequestMessage request,
			CancellationToken cancellationToken)
		{
			var rawBody = request.Content is null
				? string.Empty
				: await request.Content.ReadAsStringAsync(cancellationToken);

			string? signature = null;
			if (request.Headers.TryGetValues(WebhookSigner.SignatureHeaderName, out var values))
			{
				signature = values.FirstOrDefault();
			}

			captured.Enqueue(new CapturedWebhook(request.RequestUri, rawBody, signature));

			return responder is not null
				? responder(request)
				: new HttpResponseMessage(HttpStatusCode.OK);
		}
	}

	private sealed class GatewayTestHost(
		WebApplicationFactory<GatewayMockApp::Program> factory,
		HttpClient client,
		GatewayProcessorService processor,
		ConcurrentQueue<CapturedWebhook> capturedWebhooks,
		CapturingWebhookHandler handler) : IDisposable
	{
		public HttpClient Client { get; } = client;
		public GatewayProcessorService Processor { get; } = processor;
		public ConcurrentQueue<CapturedWebhook> CapturedWebhooks { get; } = capturedWebhooks;

		public void Dispose()
		{
			Client.Dispose();
			factory.Dispose();
			handler.Dispose();
		}
	}
}
