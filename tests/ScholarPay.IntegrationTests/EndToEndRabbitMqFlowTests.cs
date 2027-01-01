extern alias GatewayMockApp;
extern alias WorkerApp;

using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using MassTransit;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using MongoDB.Driver;
using ScholarPay.Billing.Api.Domain;
using ScholarPay.Billing.Api.Hubs;
using ScholarPay.Billing.Api.Hubs.Abstractions;
using ScholarPay.Billing.Api.Infrastructure;
using ScholarPay.Billing.Api.Models;
using ScholarPay.IntegrationTests.Infrastructure;
using ScholarPay.Shared;
using ScholarPay.Shared.Chaos;
using ScholarPay.Shared.Contracts;
using ScholarPay.Shared.Observability;
using ScholarPay.Shared.Security;
using Testcontainers.RabbitMq;
using Xunit;

using GatewayProcessorService = GatewayMockApp::ScholarPay.Gateway.Mock.Services.GatewayProcessorService;
using GatewayWebhookOptions = GatewayMockApp::ScholarPay.Gateway.Mock.Services.GatewayWebhookOptions;
using WorkerGatewayClientExtensions = WorkerApp::ScholarPay.Payments.Worker.Services.GatewayClientServiceCollectionExtensions;
using WorkerGatewayClient = WorkerApp::ScholarPay.Payments.Worker.Services.Abstractions.IGatewayClient;
using WorkerPaymentRequestedConsumer = WorkerApp::ScholarPay.Payments.Worker.Consumers.PaymentRequestedConsumer;
using WorkerPaymentRequestedFaultConsumer = WorkerApp::ScholarPay.Payments.Worker.Consumers.PaymentRequestedFaultConsumer;

namespace ScholarPay.IntegrationTests;

public sealed class ScholarPayRabbitMqFixture : IAsyncLifetime
{
	public const string Username = "guest";
	public const string Password = "guest";
	private const int AmqpPort = 5672;
	private const int ManagementPort = 15672;

	private readonly RabbitMqContainer _rabbitContainer = new RabbitMqBuilder("rabbitmq:4-management")
		.WithUsername(Username)
		.WithPassword(Password)
		.WithPortBinding(ManagementPort, assignRandomHostPort: true)
		.Build();

	public string Hostname => _rabbitContainer.Hostname;
	public ushort MappedAmqpPort => _rabbitContainer.GetMappedPublicPort(AmqpPort);
	public Uri ManagementBaseUri => new($"http://{_rabbitContainer.Hostname}:{_rabbitContainer.GetMappedPublicPort(ManagementPort)}/");

	public Task InitializeAsync() => _rabbitContainer.StartAsync();

	public async Task DisposeAsync() => await _rabbitContainer.DisposeAsync();

	public HttpClient CreateManagementClient()
	{
		var client = new HttpClient { BaseAddress = ManagementBaseUri };
		var basic = Convert.ToBase64String(Encoding.ASCII.GetBytes($"{Username}:{Password}"));
		client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Basic", basic);
		return client;
	}

	public async Task<string> CreateIsolatedVirtualHostAsync()
	{
		var vhost = $"e2e-{Guid.NewGuid():N}";
		using var mgmt = CreateManagementClient();

		var createResp = await mgmt.PutAsync(
			new Uri($"api/vhosts/{Uri.EscapeDataString(vhost)}", UriKind.Relative),
			new StringContent("{}", Encoding.UTF8, "application/json"));
		createResp.EnsureSuccessStatusCode();

		var permResp = await mgmt.PutAsync(
			new Uri($"api/permissions/{Uri.EscapeDataString(vhost)}/{Username}", UriKind.Relative),
			new StringContent("""{"configure":".*","write":".*","read":".*"}""", Encoding.UTF8, "application/json"));
		permResp.EnsureSuccessStatusCode();

		return vhost;
	}
}

[Trait("Category", "Integration")]
[Trait("Category", "E2E")]
[Collection(ScholarPayMongoFixture.CollectionName)]
public sealed class EndToEndRabbitMqFlowTests(
	ScholarPayMongoFixture mongoFixture,
	ScholarPayRabbitMqFixture rabbitFixture) : IClassFixture<ScholarPayRabbitMqFixture>
{
	private const string WebhookSecret = "e2e-webhook-signing-secret-2026";
	private const string FastOutboxPollMs = "100";
	private const int WorkerBrokerRetryCount = 2;
	private const int WorkerBrokerRetryIntervalMs = 200;
	private const string CircuitBreakerTestBreakSeconds = "1";
	private const string DlqQueueName = "payment-requested_error";

	private static readonly TimeSpan E2ETimeout = TimeSpan.FromSeconds(25);
	private static readonly JsonSerializerOptions SerializerOptions = new(JsonSerializerDefaults.Web);

	[Theory]
	[InlineData("payment-requested", "ScholarPay.Shared.Contracts:PaymentRequested")]
	[InlineData("payment-requested-fault", "MassTransit:Fault--ScholarPay.Shared.Contracts:PaymentRequested--")]
	[InlineData("payment-succeeded", "ScholarPay.Shared.Contracts:PaymentSucceeded")]
	[InlineData("payment-failed", "ScholarPay.Shared.Contracts:PaymentFailed")]
	[InlineData("payment-replay-requested", "ScholarPay.Shared.Contracts:PaymentReplayRequested")]
	public async Task RabbitMqTopologyContract_AllMassTransitQueues_AreDurableWithExpectedExchangeBindings(
		string queueName,
		string expectedSourceExchange)
	{
		var vhost = await rabbitFixture.CreateIsolatedVirtualHostAsync();
		await using var cluster = await StartThreeServiceClusterAsync(vhost, transientFailuresToInject: 0);

		using var mgmt = rabbitFixture.CreateManagementClient();
		var encodedVhost = Uri.EscapeDataString(vhost);

		using var queueDoc = await Eventually.UntilNotNullAsync(async () =>
		{
			var resp = await mgmt.GetAsync(new Uri($"api/queues/{encodedVhost}/{queueName}", UriKind.Relative));
			if (!resp.IsSuccessStatusCode)
			{
				return null;
			}

			return JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
		}, timeout: E2ETimeout, because: $"queue '{queueName}' must be declared on RabbitMQ");

		queueDoc.RootElement.GetProperty("durable").GetBoolean()
			.Should().BeTrue($"queue '{queueName}' must be durable so broker restarts never drop payment messages");

		var queueBindingsResp = await mgmt.GetAsync(new Uri($"api/queues/{encodedVhost}/{queueName}/bindings", UriKind.Relative));
		queueBindingsResp.EnsureSuccessStatusCode();
		using var queueBindingsDoc = JsonDocument.Parse(await queueBindingsResp.Content.ReadAsStringAsync());

		var queueBoundSources = queueBindingsDoc.RootElement
			.EnumerateArray()
			.Select(b => b.GetProperty("source").GetString())
			.Where(s => !string.IsNullOrEmpty(s))
			.ToArray();

		queueBoundSources.Should().Contain(
			queueName,
			$"queue '{queueName}' must be bound to its endpoint exchange '{queueName}'");

		var exchangeBindingsResp = await mgmt.GetAsync(
			new Uri($"api/exchanges/{encodedVhost}/{queueName}/bindings/destination", UriKind.Relative));
		exchangeBindingsResp.EnsureSuccessStatusCode();
		using var exchangeBindingsDoc = JsonDocument.Parse(await exchangeBindingsResp.Content.ReadAsStringAsync());

		var exchangeBoundSources = exchangeBindingsDoc.RootElement
			.EnumerateArray()
			.Select(b => b.GetProperty("source").GetString())
			.Where(s => !string.IsNullOrEmpty(s))
			.ToArray();

		exchangeBoundSources.Should().Contain(
			expectedSourceExchange,
			$"endpoint exchange '{queueName}' must be bound to contract exchange '{expectedSourceExchange}'");
	}

	[Theory]
	[InlineData(BillingDemoSeeder.K12EnrollmentId, 1, BillingDemoSeeder.DefaultCardToken, 0, 1)]
	[InlineData(BillingDemoSeeder.K12EnrollmentId, 2, BillingDemoSeeder.DefaultCardToken, 1, 2)]
	[InlineData(BillingDemoSeeder.HigherEdEnrollmentId, 1, BillingDemoSeeder.BackupAchToken, 2, 3)]
	public async Task EndToEndPaymentLifecycle_HappyAndTransientPollyRecoveryMatrix_PropagatesTraceIdAndSettles(
		string enrollmentId,
		int installmentNumber,
		string paymentMethodToken,
		int transient503Count,
		int expectedGatewayHttpAttempts)
	{
		var vhost = await rabbitFixture.CreateIsolatedVirtualHostAsync();
		await using var cluster = await StartThreeServiceClusterAsync(vhost, transientFailuresToInject: transient503Count);

		var explicitTraceId = Guid.NewGuid().ToString("N");
		var explicitSpanId = Guid.NewGuid().ToString("N")[..16];
		var w3cTraceParent = $"00-{explicitTraceId}-{explicitSpanId}-01";

		// Submit payment via real Billing.Api HTTP with explicit W3C traceparent header.
		using var postReq = new HttpRequestMessage(HttpMethod.Post, new Uri("/api/payments", UriKind.Relative))
		{
			Content = JsonContent.Create(new SubmitPaymentRequest(enrollmentId, installmentNumber, paymentMethodToken)),
		};
		postReq.Headers.Add(HeaderNames.IdempotencyKey, $"e2e-happy-{Guid.NewGuid():N}");
		postReq.Headers.Add("traceparent", w3cTraceParent);

		var postResp = await cluster.FamilyClient.SendAsync(postReq);
		postResp.StatusCode.Should().Be(HttpStatusCode.Accepted);
		var submitted = (await postResp.Content.ReadFromJsonAsync<SubmitPaymentResponse>())!.Payment;
		submitted.TraceId.Should().Be(explicitTraceId);

		// Wait for full 3-service E2E completion: Outbox -> RabbitMQ -> Worker (Polly) -> Gateway -> PaymentSucceeded -> MongoDB + SignalR!
		await Eventually.AssertAsync(async () =>
		{
			var doc = await cluster.Mongo.Payments.Find(p => p.Id == submitted.Id).FirstOrDefaultAsync();
			return doc is not null && doc.Status == PaymentStatuses.Settled;
		}, timeout: E2ETimeout, because: "payment must settle end-to-end across Billing, RabbitMQ, Worker, and Gateway");

		// Wait for live SignalR push & HMAC-signed settlement webhook delivery.
		await Eventually.AssertAsync(
			() => Task.FromResult(
				cluster.FamilySignalRUpdates.Any(u => u.PaymentId == submitted.Id && u.Status == PaymentStatuses.Settled)
				&& cluster.CapturedWebhooks.Any(w => w.Payload.PaymentId == submitted.Id)),
			timeout: E2ETimeout,
			because: "both SignalR Settled push and HMAC-signed gateway settlement webhook must arrive");

		// 1) Verify exact Polly attempt count (1 on happy path; 2 or 3 on transient 503 recovery).
		cluster.GatewayFaultHandler.TotalAttempts.Should().Be(expectedGatewayHttpAttempts);

		// 2) Verify exact W3C TraceId propagation across Billing MongoDB, Outbox, Gateway HTTP request, and Settled payment!
		var finalPayment = await cluster.Mongo.Payments.Find(p => p.Id == submitted.Id).SingleAsync();
		finalPayment.TraceId.Should().Be(explicitTraceId);
		finalPayment.GatewayTransactionId.Should().StartWith(IdPrefixes.GatewayTransaction);

		var outboxDoc = await cluster.Mongo.OutboxMessages.Find(FilterDefinition<OutboxMessage>.Empty).SingleAsync();
		outboxDoc.TraceId.Should().Be(explicitTraceId);
		outboxDoc.PublishedAtUtc.Should().NotBeNull();

		cluster.GatewayFaultHandler.CapturedWorkerTraceIds
			.Should().Contain(
				explicitTraceId,
				"W3C TraceId from the original HTTP traceparent must propagate through MongoDB Outbox and RabbitMQ into Payments.Worker's Gateway HTTP call");

		// 3) Verify HMAC-SHA256 webhook signature using constant-time WebhookSigner.
		var webhook = cluster.CapturedWebhooks.Single(w => w.Payload.PaymentId == submitted.Id);
		WebhookSigner.VerifySignature(
				payload: webhook.RawBody,
				signatureHeader: webhook.SignatureHeader,
				secret: WebhookSecret)
			.Should().BeTrue("gateway settlement webhook must carry a valid HMAC-SHA256 signature");
		webhook.Payload.SettledAmountCents.Should().Be(finalPayment.AmountCents);
		webhook.Payload.GatewayTransactionId.Should().Be(finalPayment.GatewayTransactionId);

		// 4) Verify ZERO messages entered the RabbitMQ DLQ.
		var dlqMessages = await PeekRabbitMqQueueAsync(vhost, DlqQueueName);
		dlqMessages.Should().BeEmpty("recovered/happy payments must never land in payment-requested_error DLQ");

		// 5) Verify ledger conservation with zero in-flight Processing locks.
		await LedgerConservationAsserter.AssertConservedAsync(cluster.Mongo, requireNoInFlightProcessing: true);
	}

	[Theory]
	[InlineData(BillingDemoSeeder.K12EnrollmentId, 1, BillingDemoSeeder.DefaultCardToken)]
	[InlineData(BillingDemoSeeder.HigherEdEnrollmentId, 1, BillingDemoSeeder.BackupAchToken)]
	public async Task EndToEndSustainedOutage_MovesToPhysicalRabbitMqDlqWithFaultHeaders_ThenAuditedReplayRecoversToSettled(
		string enrollmentId,
		int installmentNumber,
		string paymentMethodToken)
	{
		var vhost = await rabbitFixture.CreateIsolatedVirtualHostAsync();
		await using var cluster = await StartThreeServiceClusterAsync(vhost, transientFailuresToInject: 0);

		// 1) Dial real Gateway.Mock Chaos 503 failure rate to 100%.
		var chaosResp = await cluster.GatewayClient.PutAsJsonAsync(
			new Uri("/api/chaos", UriKind.Relative),
			new ChaosSettings
			{
				GatewayFailureRatePercent = 100,
				GatewayLatencyMs = 0,
				InjectDuplicateWebhook = false,
				DropSettlementWebhook = false,
				AmountDriftCents = 0,
				UpdatedBy = "e2e-admin",
			});
		chaosResp.EnsureSuccessStatusCode();

		// 2) Submit payment via real Billing.Api -> Outbox -> RabbitMQ -> Worker -> Gateway 503 storm -> DLQ!
		using var postReq = new HttpRequestMessage(HttpMethod.Post, new Uri("/api/payments", UriKind.Relative))
		{
			Content = JsonContent.Create(new SubmitPaymentRequest(enrollmentId, installmentNumber, paymentMethodToken)),
		};
		postReq.Headers.Add(HeaderNames.IdempotencyKey, $"e2e-dlq-{Guid.NewGuid():N}");

		var postResp = await cluster.FamilyClient.SendAsync(postReq);
		postResp.StatusCode.Should().Be(HttpStatusCode.Accepted);
		var submitted = (await postResp.Content.ReadFromJsonAsync<SubmitPaymentResponse>())!.Payment;

		// 3) Wait for retries to exhaust -> MongoDB Failed + SignalR Failed + physical RabbitMQ DLQ message!
		await Eventually.AssertAsync(async () =>
		{
			var doc = await cluster.Mongo.Payments.Find(p => p.Id == submitted.Id).FirstOrDefaultAsync();
			return doc is not null && doc.Status == PaymentStatuses.Failed;
		}, timeout: E2ETimeout, because: "sustained 100% 503 outage must exhaust retries and mark payment Failed");

		await Eventually.AssertAsync(
			() => Task.FromResult(
				cluster.FamilySignalRUpdates.Any(u => u.PaymentId == submitted.Id && u.Status == PaymentStatuses.Failed)),
			timeout: E2ETimeout,
			because: "SignalR must notify the family of the Failed transition");

		var failedPayment = await cluster.Mongo.Payments.Find(p => p.Id == submitted.Id).SingleAsync();
		failedPayment.ErrorCode.Should().BeOneOf("GATEWAY_503", "GATEWAY_CIRCUIT_OPEN");

		var failedEnrollment = await cluster.Mongo.Enrollments.Find(e => e.Id == enrollmentId).SingleAsync();
		failedEnrollment.Installments.Single(i => i.InstallmentNumber == installmentNumber)
			.Status.Should().Be(InstallmentStatuses.Failed);

		// 4) Inspect physical RabbitMQ payment-requested_error DLQ via Management API and verify MT-Fault-* headers!
		var dlqMessages = await Eventually.UntilNotNullAsync(async () =>
		{
			var peeked = await PeekRabbitMqQueueAsync(vhost, DlqQueueName);
			return peeked.Count > 0 ? peeked : null;
		}, timeout: E2ETimeout, because: "exhausted message must physically reside in RabbitMQ payment-requested_error DLQ");

		var faultedEntry = dlqMessages.Single(m => m.Payload.Contains(submitted.Id, StringComparison.Ordinal));
		faultedEntry.Headers.Should().ContainKey("MT-Fault-ExceptionType");
		faultedEntry.Headers.Should().ContainKey("MT-Fault-Message");
		faultedEntry.Headers.Should().ContainKey("MT-Host-MachineName");

		// 5) Reset Gateway.Mock Chaos back to 0% and wait for short 1s circuit-breaker break window to expire.
		var resetResp = await cluster.GatewayClient.PostAsync(new Uri("/api/chaos/reset", UriKind.Relative), content: null);
		resetResp.EnsureSuccessStatusCode();
		await Task.Delay(TimeSpan.FromSeconds(1.2));

		// 6) Publish audited PaymentReplayRequested on REAL RabbitMQ -> Billing replays via Outbox -> Worker -> Gateway -> Settled!
		var billingBus = cluster.BillingFactory.Services.GetRequiredService<IBus>();
		await billingBus.Publish(new PaymentReplayRequested(
			PaymentId: submitted.Id,
			ExceptionId: "EXC-E2E-DLQ-001",
			RequestedBy: "adm-001",
			ReasonCode: "GATEWAY_OUTAGE_RESOLVED",
			TraceId: Guid.NewGuid().ToString("N"),
			RequestedAtUtc: DateTimeOffset.UtcNow));

		await Eventually.AssertAsync(async () =>
		{
			var doc = await cluster.Mongo.Payments.Find(p => p.Id == submitted.Id).FirstOrDefaultAsync();
			return doc is not null && doc.Status == PaymentStatuses.Settled;
		}, timeout: E2ETimeout, because: "audited replay after Chaos reset must recover payment to Settled");

		await Eventually.AssertAsync(
			() => Task.FromResult(
				cluster.FamilySignalRUpdates.Any(u => u.PaymentId == submitted.Id && u.Status == PaymentStatuses.Settled)
				&& cluster.CapturedWebhooks.Any(w => w.Payload.PaymentId == submitted.Id)),
			timeout: E2ETimeout,
			because: "recovered payment must push SignalR Settled and deliver verified settlement webhook");

		var recoveredWebhook = cluster.CapturedWebhooks.Single(w => w.Payload.PaymentId == submitted.Id);
		WebhookSigner.VerifySignature(
				payload: recoveredWebhook.RawBody,
				signatureHeader: recoveredWebhook.SignatureHeader,
				secret: WebhookSecret)
			.Should().BeTrue();

		await LedgerConservationAsserter.AssertConservedAsync(cluster.Mongo, requireNoInFlightProcessing: true);
	}

	private async Task<ThreeServiceCluster> StartThreeServiceClusterAsync(
		string rabbitVhost,
		int transientFailuresToInject)
	{
		var capturedWebhooks = new ConcurrentQueue<CapturedWebhook>();
		var webhookHandler = new CapturingWebhookHandler(capturedWebhooks);

		// 1) Start real Gateway.Mock with captured HMAC webhook delivery.
		var gatewayFactory = new WebApplicationFactory<GatewayMockApp::Program>().WithWebHostBuilder(builder =>
		{
			builder.ConfigureAppConfiguration((_, config) =>
			{
				config.AddInMemoryCollection(new Dictionary<string, string?>
				{
					[$"{GatewayWebhookOptions.SectionName}:ReconciliationWebhookUrl"] = "http://reconciliation.local/api/webhooks/settlement",
					[$"{GatewayWebhookOptions.SectionName}:Secret"] = WebhookSecret,
					[$"{GatewayWebhookOptions.SectionName}:DeliveryDelayMs"] = "0",
				});
			});
			builder.ConfigureServices(services =>
			{
				services.AddHttpClient(GatewayProcessorService.WebhookClientName)
					.ConfigurePrimaryHttpMessageHandler(() => webhookHandler);
			});
		});

		var gatewayClient = gatewayFactory.CreateClient();
		var gatewayFaultHandler = new TransientFaultInjectorHandler(
			gatewayFactory.Server.CreateHandler(),
			transientFailuresToInject);

		// 2) Start real Billing.Api connected to real MongoDB rs0 AND real RabbitMQ vhost.
		var billingFactory = mongoFixture.CreateIsolatedBillingFactory(
			useInMemoryTransport: false,
			skipOutboxPublisher: false,
			configure: builder =>
			{
				builder.UseSetting("Messaging:RabbitMqHost", rabbitFixture.Hostname);
				builder.UseSetting("Messaging:RabbitMqPort", rabbitFixture.MappedAmqpPort.ToString(System.Globalization.CultureInfo.InvariantCulture));
				builder.UseSetting("Messaging:RabbitMqVirtualHost", rabbitVhost);
				builder.UseSetting("Messaging:RabbitMqUser", ScholarPayRabbitMqFixture.Username);
				builder.UseSetting("Messaging:RabbitMqPass", ScholarPayRabbitMqFixture.Password);
				builder.UseSetting("Messaging:OutboxPollIntervalMs", FastOutboxPollMs);
				builder.ConfigureServices(services =>
				{
					services.AddOptions<MassTransitHostOptions>()
						.Configure(o => o.WaitUntilStarted = true);
				});
			});

		var tokenService = billingFactory.Services.GetRequiredService<JwtTokenService>();
		var familyJwt = tokenService.IssueToken(
			BillingDemoSeeder.DemoPayerId,
			"Jordan Rivera",
			"jordan.rivera@example.com",
			Roles.Family);

		var familyClient = billingFactory.CreateClient();
		familyClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", familyJwt);

		// 3) Connect live SignalR client to Billing.Api (/hubs/payments?access_token=...).
		var signalRUpdates = new ConcurrentQueue<PaymentStatusUpdate>();
		var hubUri = new Uri(
			billingFactory.Server.BaseAddress,
			$"{PaymentStatusHub.HubPath}?access_token={Uri.EscapeDataString(familyJwt)}");

		var signalRConnection = new HubConnectionBuilder()
			.WithUrl(hubUri, options =>
			{
				options.HttpMessageHandlerFactory = _ => billingFactory.Server.CreateHandler();
				options.Transports = HttpTransportType.LongPolling;
			})
			.Build();
		signalRConnection.On<PaymentStatusUpdate>(
			nameof(IPaymentStatusClient.PaymentStatusChanged),
			update => signalRUpdates.Enqueue(update));
		await signalRConnection.StartAsync();

		// 4) Start real Payments.Worker host connected to the SAME RabbitMQ vhost and real Gateway.Mock via Polly!
		var workerBuilder = Host.CreateApplicationBuilder();
		workerBuilder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
		{
			["Gateway:BaseUrl"] = gatewayFactory.Server.BaseAddress.ToString(),
			["Gateway:BreakDurationSeconds"] = CircuitBreakerTestBreakSeconds,
		});
		workerBuilder.AddScholarPayObservability(ServiceNames.PaymentsWorker);
		WorkerGatewayClientExtensions.AddGatewayHttpClient(workerBuilder.Services, workerBuilder.Configuration);
		workerBuilder.Services
			.AddHttpClient<WorkerGatewayClient, WorkerApp::ScholarPay.Payments.Worker.Services.GatewayHttpClient>()
			.ConfigurePrimaryHttpMessageHandler(() => gatewayFaultHandler);

		workerBuilder.Services.AddMassTransit(bus =>
		{
			bus.SetKebabCaseEndpointNameFormatter();
			bus.AddConsumer<WorkerPaymentRequestedConsumer>(cfg =>
			{
				cfg.UseMessageRetry(retry =>
					retry.Interval(WorkerBrokerRetryCount, TimeSpan.FromMilliseconds(WorkerBrokerRetryIntervalMs)));
			});
			bus.AddConsumer<WorkerPaymentRequestedFaultConsumer>();

			bus.UsingRabbitMq((context, cfg) =>
			{
				cfg.Host(rabbitFixture.Hostname, rabbitFixture.MappedAmqpPort, rabbitVhost, host =>
				{
					host.Username(ScholarPayRabbitMqFixture.Username);
					host.Password(ScholarPayRabbitMqFixture.Password);
				});

				cfg.ConfigureEndpoints(context);
			});
		});

		workerBuilder.Services.AddOptions<MassTransitHostOptions>()
			.Configure(o => o.WaitUntilStarted = true);

		var workerHost = workerBuilder.Build();
		await workerHost.StartAsync();

		return new ThreeServiceCluster(
			gatewayFactory,
			gatewayClient,
			gatewayFaultHandler,
			billingFactory,
			familyClient,
			signalRConnection,
			signalRUpdates,
			capturedWebhooks,
			workerHost);
	}

	private async Task<IReadOnlyList<RabbitMqPeekedMessage>> PeekRabbitMqQueueAsync(string vhost, string queueName)
	{
		using var mgmt = rabbitFixture.CreateManagementClient();
		var encodedVhost = Uri.EscapeDataString(vhost);
		var response = await mgmt.PostAsync(
			new Uri($"api/queues/{encodedVhost}/{queueName}/get", UriKind.Relative),
			new StringContent(
				"""{"count":10,"ackmode":"ack_requeue_true","encoding":"auto"}""",
				Encoding.UTF8,
				"application/json"));

		if (response.StatusCode == HttpStatusCode.NotFound)
		{
			return [];
		}

		response.EnsureSuccessStatusCode();
		using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
		var messages = new List<RabbitMqPeekedMessage>();

		foreach (var item in doc.RootElement.EnumerateArray())
		{
			var payload = item.GetProperty("payload").GetString() ?? string.Empty;
			var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

			if (item.TryGetProperty("properties", out var props)
				&& props.TryGetProperty("headers", out var hdrs)
				&& hdrs.ValueKind == JsonValueKind.Object)
			{
				foreach (var prop in hdrs.EnumerateObject())
				{
					headers[prop.Name] = prop.Value.ToString();
				}
			}

			messages.Add(new RabbitMqPeekedMessage(payload, headers));
		}

		return messages;
	}

	private sealed record CapturedWebhook(
		string RawBody,
		string SignatureHeader,
		GatewaySettlementWebhook Payload);

	private sealed record RabbitMqPeekedMessage(
		string Payload,
		IReadOnlyDictionary<string, string> Headers);

	private sealed class CapturingWebhookHandler(ConcurrentQueue<CapturedWebhook> sink) : HttpMessageHandler
	{
		protected override async Task<HttpResponseMessage> SendAsync(
			HttpRequestMessage request,
			CancellationToken cancellationToken)
		{
			var rawBody = await request.Content!.ReadAsStringAsync(cancellationToken);
			var sig = request.Headers.TryGetValues(HeaderNames.WebhookSignature, out var values)
				? values.FirstOrDefault() ?? string.Empty
				: string.Empty;
			var parsed = JsonSerializer.Deserialize<GatewaySettlementWebhook>(rawBody, SerializerOptions)!;

			sink.Enqueue(new CapturedWebhook(rawBody, sig, parsed));
			return new HttpResponseMessage(HttpStatusCode.OK);
		}
	}

	private sealed class TransientFaultInjectorHandler(
		HttpMessageHandler innerHandler,
		int transientFailuresToInject) : DelegatingHandler(innerHandler)
	{
		private int _remainingFailures = transientFailuresToInject;
		private int _totalAttempts;

		public int TotalAttempts => Volatile.Read(ref _totalAttempts);
		public ConcurrentQueue<string> CapturedWorkerTraceIds { get; } = new();

		protected override Task<HttpResponseMessage> SendAsync(
			HttpRequestMessage request,
			CancellationToken cancellationToken)
		{
			Interlocked.Increment(ref _totalAttempts);

			var activeTraceId = Activity.Current?.TraceId.ToString();
			if (!string.IsNullOrWhiteSpace(activeTraceId))
			{
				CapturedWorkerTraceIds.Enqueue(activeTraceId);
			}

			if (Interlocked.Decrement(ref _remainingFailures) >= 0)
			{
				return Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)
				{
					Content = new StringContent("""{"error":"Injected transient 503"}""", Encoding.UTF8, "application/json"),
				});
			}

			return base.SendAsync(request, cancellationToken);
		}
	}

	private sealed class ThreeServiceCluster(
		WebApplicationFactory<GatewayMockApp::Program> gatewayFactory,
		HttpClient gatewayClient,
		TransientFaultInjectorHandler gatewayFaultHandler,
		WebApplicationFactory<Program> billingFactory,
		HttpClient familyClient,
		HubConnection signalRConnection,
		ConcurrentQueue<PaymentStatusUpdate> familySignalRUpdates,
		ConcurrentQueue<CapturedWebhook> capturedWebhooks,
		IHost workerHost) : IAsyncDisposable
	{
		public WebApplicationFactory<Program> BillingFactory { get; } = billingFactory;
		public BillingMongoContext Mongo { get; } = billingFactory.Services.GetRequiredService<BillingMongoContext>();
		public HttpClient GatewayClient { get; } = gatewayClient;
		public TransientFaultInjectorHandler GatewayFaultHandler { get; } = gatewayFaultHandler;
		public HttpClient FamilyClient { get; } = familyClient;
		public ConcurrentQueue<PaymentStatusUpdate> FamilySignalRUpdates { get; } = familySignalRUpdates;
		public ConcurrentQueue<CapturedWebhook> CapturedWebhooks { get; } = capturedWebhooks;

		public async ValueTask DisposeAsync()
		{
			await signalRConnection.DisposeAsync();
			await workerHost.StopAsync();
			workerHost.Dispose();
			FamilyClient.Dispose();
			await BillingFactory.DisposeAsync();
			GatewayClient.Dispose();
			await gatewayFactory.DisposeAsync();
		}
	}
}
