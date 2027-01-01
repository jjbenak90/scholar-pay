extern alias GatewayMockApp;
extern alias ReconciliationApp;
extern alias WorkerApp;

using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using MassTransit;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using MongoDB.Driver;
using ScholarPay.Billing.Api.Domain;
using ScholarPay.Billing.Api.Infrastructure;
using ScholarPay.Billing.Api.Models;
using ScholarPay.IntegrationTests.Infrastructure;
using ScholarPay.Shared;
using ScholarPay.Shared.Chaos;
using ScholarPay.Shared.Contracts;
using ScholarPay.Shared.Observability;
using ScholarPay.Shared.Security;
using Xunit;

using AdminChaosController = ReconciliationApp::ScholarPay.Reconciliation.Api.Controllers.AdminChaosController;
using AuditActions = ReconciliationApp::ScholarPay.Reconciliation.Api.Domain.AuditActions;
using AuditEntry = ReconciliationApp::ScholarPay.Reconciliation.Api.Domain.AuditEntry;
using GatewayProcessorService = GatewayMockApp::ScholarPay.Gateway.Mock.Services.GatewayProcessorService;
using GatewayWebhookOptions = GatewayMockApp::ScholarPay.Gateway.Mock.Services.GatewayWebhookOptions;
using ReconciliationExceptionRecord = ReconciliationApp::ScholarPay.Reconciliation.Api.Domain.ReconciliationExceptionRecord;
using ReconciliationExceptionStatuses = ReconciliationApp::ScholarPay.Reconciliation.Api.Domain.ReconciliationExceptionStatuses;
using ReconciliationMongoContext = ReconciliationApp::ScholarPay.Reconciliation.Api.Infrastructure.ReconciliationMongoContext;
using ReconciliationSweepRequest = ReconciliationApp::ScholarPay.Reconciliation.Api.Models.ReconciliationSweepRequest;
using ReconciliationSweepResponse = ReconciliationApp::ScholarPay.Reconciliation.Api.Models.ReconciliationSweepResponse;
using TriageActionRequest = ReconciliationApp::ScholarPay.Reconciliation.Api.Models.TriageActionRequest;
using WebhookVerificationOptions = ReconciliationApp::ScholarPay.Reconciliation.Api.Services.WebhookVerificationOptions;
using WorkerGatewayClient = WorkerApp::ScholarPay.Payments.Worker.Services.Abstractions.IGatewayClient;
using WorkerGatewayClientExtensions = WorkerApp::ScholarPay.Payments.Worker.Services.GatewayClientServiceCollectionExtensions;
using WorkerPaymentRequestedConsumer = WorkerApp::ScholarPay.Payments.Worker.Consumers.PaymentRequestedConsumer;
using WorkerPaymentRequestedFaultConsumer = WorkerApp::ScholarPay.Payments.Worker.Consumers.PaymentRequestedFaultConsumer;

namespace ScholarPay.IntegrationTests;

[Trait("Category", "Integration")]
[Trait("Category", "E2E")]
[Trait("Category", "Reconciliation")]
[Collection(ScholarPayMongoFixture.CollectionName)]
public sealed class FourServiceChaosE2ETests(
	ScholarPayMongoFixture mongoFixture,
	ScholarPayRabbitMqFixture rabbitFixture) : IClassFixture<ScholarPayRabbitMqFixture>
{
	private const string SharedWebhookSecret = "four-service-chaos-e2e-webhook-secret-2026!";
	private const string FastOutboxPollMs = "100";
	private const int WorkerBrokerRetryCount = 2;
	private const int WorkerBrokerRetryIntervalMs = 200;
	private const string CircuitBreakerTestBreakSeconds = "1";

	private static readonly TimeSpan E2ETimeout = TimeSpan.FromSeconds(25);
	private static readonly JsonSerializerOptions SerializerOptions = new(JsonSerializerDefaults.Web);

	[Theory]
	[InlineData("drop-settlement", false, true, 0L, ExceptionTypes.MissingSettlement, -84_450L)]
	[InlineData("duplicate-webhook", true, false, 0L, ExceptionTypes.DuplicateCharge, 84_450L)]
	[InlineData("amount-drift", false, false, -250L, ExceptionTypes.AmountMismatch, -250L)]
	public async Task FourServiceChaosMatrix_RealBillingWorkerGatewayReconciliation_DetectsAndTriagesAllWebhookChaosModes(
		string scenarioName,
		bool injectDuplicateWebhook,
		bool dropSettlementWebhook,
		long amountDriftCents,
		string expectedExceptionType,
		long expectedDriftCents)
	{
		var vhost = await rabbitFixture.CreateIsolatedVirtualHostAsync();
		await using var cluster = await StartFourServiceClusterAsync(vhost);

		// 1) Admin configures Chaos via Reconciliation.Api's AdminChaosController -> proxied to Gateway.Mock!
		var chaosResp = await cluster.AdminReconciliationClient.PutAsJsonAsync(
			new Uri("/api/admin/chaos", UriKind.Relative),
			new ChaosSettings
			{
				GatewayFailureRatePercent = 0,
				GatewayLatencyMs = 0,
				InjectDuplicateWebhook = injectDuplicateWebhook,
				DropSettlementWebhook = dropSettlementWebhook,
				AmountDriftCents = amountDriftCents,
			});
		chaosResp.StatusCode.Should().Be(HttpStatusCode.OK, scenarioName);

		// 2) Family submits tuition payment via real Billing.Api.
		using var payReq = new HttpRequestMessage(HttpMethod.Post, new Uri("/api/payments", UriKind.Relative))
		{
			Content = JsonContent.Create(new SubmitPaymentRequest(
				BillingDemoSeeder.K12EnrollmentId,
				InstallmentNumber: 1,
				BillingDemoSeeder.DefaultCardToken)),
		};
		payReq.Headers.Add(HeaderNames.IdempotencyKey, $"4svc-{scenarioName}-{Guid.NewGuid():N}");

		var payResp = await cluster.FamilyBillingClient.SendAsync(payReq);
		payResp.StatusCode.Should().Be(HttpStatusCode.Accepted);
		var payment = (await payResp.Content.ReadFromJsonAsync<SubmitPaymentResponse>())!.Payment;

		// 3) Wait for Billing -> Outbox -> RabbitMQ -> Worker -> Gateway -> RabbitMQ -> Reconciliation ledger + HMAC webhooks!
		var expectedWebhookCount = dropSettlementWebhook ? 0L : (injectDuplicateWebhook ? 2L : 1L);

		await Eventually.AssertAsync(async () =>
		{
			var ledgerReady = await cluster.ReconciliationMongo.LedgerEntries
				.Find(l => l.PaymentId == payment.Id)
				.AnyAsync();
			var settlementsCount = await cluster.ReconciliationMongo.GatewaySettlements
				.CountDocumentsAsync(s => s.PaymentId == payment.Id);
			return ledgerReady && settlementsCount == expectedWebhookCount;
		}, timeout: E2ETimeout, because: $"scenario '{scenarioName}' must record ledger and {expectedWebhookCount} HMAC webhook(s)");

		// 4) Admin runs Reconciliation Sweep -> asserts exact exception classification, integer-cent drift, and snapshots!
		var sweepResp = await cluster.AdminReconciliationClient.PostAsJsonAsync(
			new Uri("/api/reconciliation/sweep", UriKind.Relative),
			new ReconciliationSweepRequest(GracePeriodSeconds: 0));
		sweepResp.StatusCode.Should().Be(HttpStatusCode.OK);
		var sweep = (await sweepResp.Content.ReadFromJsonAsync<ReconciliationSweepResponse>())!;
		sweep.NewlyRaisedCount.Should().Be(1, scenarioName);
		sweep.Summary.OpenByType[expectedExceptionType].Should().Be(1, scenarioName);

		var exceptions = (await cluster.AdminReconciliationClient
			.GetFromJsonAsync<IReadOnlyList<ReconciliationExceptionRecord>>(
				new Uri($"/api/reconciliation/exceptions?paymentId={payment.Id}", UriKind.Relative)))!;
		var exception = exceptions.Should().ContainSingle(scenarioName).Subject;
		exception.ExceptionType.Should().Be(expectedExceptionType);
		exception.DriftAmountCents.Should().Be(expectedDriftCents);
		exception.InternalSnapshotJson.Should().Contain(payment.Id);

		// 5) Admin resolves exception with mandatory reason code and verifies immutable audit log!
		var resolveResp = await cluster.AdminReconciliationClient.PostAsJsonAsync(
			new Uri($"/api/reconciliation/exceptions/{exception.Id}/resolve", UriKind.Relative),
			new TriageActionRequest("OPS_VERIFIED_ADJUSTMENT", $"Resolved {scenarioName}"));
		resolveResp.StatusCode.Should().Be(HttpStatusCode.OK);

		var audit = (await cluster.AdminReconciliationClient
			.GetFromJsonAsync<IReadOnlyList<AuditEntry>>(
				new Uri($"/api/audit?paymentId={payment.Id}", UriKind.Relative)))!;
		audit.Should().Contain(a =>
			a.Action == AuditActions.ExceptionResolved
			&& a.ReasonCode == "OPS_VERIFIED_ADJUSTMENT"
			&& a.Actor == "adm-001");
	}

	[Fact]
	public async Task FourServiceOrphanAndDlqReplayLifecycle_DetectsOrphanAndRecoversDlqToAutoResolvedWithAudit()
	{
		var vhost = await rabbitFixture.CreateIsolatedVirtualHostAsync();
		await using var cluster = await StartFourServiceClusterAsync(vhost);

		// 1) Orphan settlement: deliver a legitimately signed webhook for an unknown PaymentId -> sweep flags ORPHAN_SETTLEMENT.
		var orphanBody = JsonSerializer.Serialize(
			new GatewaySettlementWebhook(
				WebhookId: "WHK-4SVC-ORPHAN",
				GatewayTransactionId: "GW-4SVC-ORPHAN",
				PaymentId: "PAY-UNKNOWN-4SVC",
				InstitutionId: BillingDemoSeeder.LincolnInstitutionId,
				SettledAmountCents: 50_000,
				Currency: CurrencyCodes.Usd,
				Status: "Settled",
				SettledAtUtc: DateTimeOffset.UtcNow),
			SerializerOptions);
		var orphanSig = WebhookSigner.ComputeSignature(orphanBody, SharedWebhookSecret);
		using var orphanReq = new HttpRequestMessage(HttpMethod.Post, new Uri("/api/webhooks/settlement", UriKind.Relative))
		{
			Content = new StringContent(orphanBody, Encoding.UTF8, "application/json"),
		};
		orphanReq.Headers.Add(HeaderNames.WebhookSignature, orphanSig);
		(await cluster.AnonymousReconciliationClient.SendAsync(orphanReq)).StatusCode.Should().Be(HttpStatusCode.Accepted);

		var orphanSweep = (await (await cluster.AdminReconciliationClient.PostAsJsonAsync(
			new Uri("/api/reconciliation/sweep", UriKind.Relative),
			new ReconciliationSweepRequest(GracePeriodSeconds: 0)))
			.Content.ReadFromJsonAsync<ReconciliationSweepResponse>())!;
		orphanSweep.Summary.OpenByType[ExceptionTypes.OrphanSettlement].Should().Be(1);

		// 2) Sustained 100% 503 Chaos -> DLQ_FAILURE automatically raised in Reconciliation.Api -> Admin resets Chaos & Replays -> Auto-Resolved!
		(await cluster.AdminReconciliationClient.PutAsJsonAsync(
			new Uri("/api/admin/chaos", UriKind.Relative),
			new ChaosSettings { GatewayFailureRatePercent = 100 })).StatusCode.Should().Be(HttpStatusCode.OK);

		using var payReq = new HttpRequestMessage(HttpMethod.Post, new Uri("/api/payments", UriKind.Relative))
		{
			Content = JsonContent.Create(new SubmitPaymentRequest(
				BillingDemoSeeder.HigherEdEnrollmentId,
				InstallmentNumber: 1,
				BillingDemoSeeder.BackupAchToken)),
		};
		payReq.Headers.Add(HeaderNames.IdempotencyKey, $"4svc-dlq-{Guid.NewGuid():N}");
		var payResp = await cluster.FamilyBillingClient.SendAsync(payReq);
		payResp.StatusCode.Should().Be(HttpStatusCode.Accepted);
		var payment = (await payResp.Content.ReadFromJsonAsync<SubmitPaymentResponse>())!.Payment;

		// Wait for real RabbitMQ DLQ fault consumer -> Reconciliation.Api DLQ_FAILURE exception!
		var dlqException = await Eventually.UntilNotNullAsync(async () =>
		{
			var list = await cluster.AdminReconciliationClient
				.GetFromJsonAsync<IReadOnlyList<ReconciliationExceptionRecord>>(
					new Uri($"/api/reconciliation/exceptions?paymentId={payment.Id}&exceptionType={ExceptionTypes.DlqFailure}", UriKind.Relative));
			return list is { Count: > 0 } ? list[0] : null;
		}, timeout: E2ETimeout, because: "100% 503 storm must surface DLQ_FAILURE in Reconciliation.Api");

		// Admin resets Chaos via Reconciliation.Api proxy and waits for 1s circuit-breaker break window.
		(await cluster.AdminReconciliationClient.PostAsync(
			new Uri("/api/admin/chaos/reset", UriKind.Relative),
			content: null)).StatusCode.Should().Be(HttpStatusCode.OK);
		await Task.Delay(TimeSpan.FromSeconds(1.2));

		// Admin triggers audited Replay via POST /api/reconciliation/exceptions/{id}/replay!
		var replayResp = await cluster.AdminReconciliationClient.PostAsJsonAsync(
			new Uri($"/api/reconciliation/exceptions/{dlqException.Id}/replay", UriKind.Relative),
			new TriageActionRequest("GATEWAY_OUTAGE_CLEARED", "Replaying after processor recovery"));
		replayResp.StatusCode.Should().Be(HttpStatusCode.Accepted);

		// Wait for full 4-service recovery: Billing Settled + Reconciliation Succeeded ledger + HMAC webhook delivered!
		await Eventually.AssertAsync(async () =>
		{
			var billingPayment = await cluster.BillingMongo.Payments.Find(p => p.Id == payment.Id).FirstOrDefaultAsync();
			var recLedger = await cluster.ReconciliationMongo.LedgerEntries.Find(l => l.PaymentId == payment.Id).FirstOrDefaultAsync();
			var recWebhook = await cluster.ReconciliationMongo.GatewaySettlements.Find(s => s.PaymentId == payment.Id).AnyAsync();
			return billingPayment?.Status == PaymentStatuses.Settled
				&& recLedger?.Status == ReconciliationApp::ScholarPay.Reconciliation.Api.Domain.LedgerEntryStatuses.Succeeded
				&& recWebhook;
		}, timeout: E2ETimeout, because: "Admin replay must recover payment across all 4 services and deliver signed webhook");

		// Next Reconciliation sweep auto-resolves the Replayed DLQ_FAILURE exception cleanly!
		var finalSweep = (await (await cluster.AdminReconciliationClient.PostAsJsonAsync(
			new Uri("/api/reconciliation/sweep", UriKind.Relative),
			new ReconciliationSweepRequest(GracePeriodSeconds: 0)))
			.Content.ReadFromJsonAsync<ReconciliationSweepResponse>())!;
		finalSweep.AutoResolvedCount.Should().Be(1);

		var healedException = await cluster.AdminReconciliationClient
			.GetFromJsonAsync<ReconciliationExceptionRecord>(
				new Uri($"/api/reconciliation/exceptions/{dlqException.Id}", UriKind.Relative));
		healedException!.Status.Should().Be(ReconciliationExceptionStatuses.Resolved);

		await LedgerConservationAsserter.AssertConservedAsync(cluster.BillingMongo, requireNoInFlightProcessing: true);
	}

	private async Task<FourServiceCluster> StartFourServiceClusterAsync(string rabbitVhost)
	{
		var recDbName = $"scholarpay_rec_e2e_{Guid.NewGuid():N}";
		HttpMessageHandler? gatewayHandlerRef = null;
		HttpMessageHandler? reconciliationHandlerRef = null;

		// 1) Start real Reconciliation.Api connected to real MongoDB rs0 + real RabbitMQ vhost.
		var reconciliationFactory = new WebApplicationFactory<ReconciliationApp::Program>().WithWebHostBuilder(builder =>
		{
			builder.UseSetting("Mongo:ConnectionString", mongoFixture.ConnectionString);
			builder.UseSetting("Mongo:DatabaseName", recDbName);
			builder.UseSetting("Mongo:SkipStartupInitialization", "false");
			builder.UseSetting("Messaging:UseInMemoryTransport", "false");
			builder.UseSetting("Messaging:RabbitMqHost", rabbitFixture.Hostname);
			builder.UseSetting("Messaging:RabbitMqPort", rabbitFixture.MappedAmqpPort.ToString(CultureInfo.InvariantCulture));
			builder.UseSetting("Messaging:RabbitMqVirtualHost", rabbitVhost);
			builder.UseSetting("Messaging:RabbitMqUser", ScholarPayRabbitMqFixture.Username);
			builder.UseSetting("Messaging:RabbitMqPass", ScholarPayRabbitMqFixture.Password);
			builder.UseSetting($"{WebhookVerificationOptions.SectionName}:Secret", SharedWebhookSecret);
			builder.UseSetting("Gateway:BaseUrl", "http://gateway.local/");
			builder.ConfigureServices(services =>
			{
				services.AddOptions<MassTransitHostOptions>().Configure(o => o.WaitUntilStarted = true);
				services.AddHttpClient(AdminChaosController.GatewayClientName)
					.ConfigurePrimaryHttpMessageHandler(() => new DeferredDelegatingHandler(() => gatewayHandlerRef!));
			});
		});
		var anonRecClient = reconciliationFactory.CreateClient();
		reconciliationHandlerRef = reconciliationFactory.Server.CreateHandler();

		// 2) Start real Gateway.Mock delivering REAL HMAC-signed webhooks directly into Reconciliation.Api!
		var gatewayFactory = new WebApplicationFactory<GatewayMockApp::Program>().WithWebHostBuilder(builder =>
		{
			builder.ConfigureAppConfiguration((_, config) =>
			{
				config.AddInMemoryCollection(new Dictionary<string, string?>
				{
					[$"{GatewayWebhookOptions.SectionName}:ReconciliationWebhookUrl"] =
						new Uri(reconciliationFactory.Server.BaseAddress, "/api/webhooks/settlement").ToString(),
					[$"{GatewayWebhookOptions.SectionName}:Secret"] = SharedWebhookSecret,
					[$"{GatewayWebhookOptions.SectionName}:DeliveryDelayMs"] = "0",
				});
			});
			builder.ConfigureServices(services =>
			{
				services.AddHttpClient(GatewayProcessorService.WebhookClientName)
					.ConfigurePrimaryHttpMessageHandler(() => new DeferredDelegatingHandler(() => reconciliationHandlerRef!));
			});
		});
		using var warmGateway = gatewayFactory.CreateClient();
		gatewayHandlerRef = gatewayFactory.Server.CreateHandler();

		// 3) Start real Billing.Api connected to real MongoDB rs0 + SAME RabbitMQ vhost.
		var billingFactory = mongoFixture.CreateIsolatedBillingFactory(
			useInMemoryTransport: false,
			skipOutboxPublisher: false,
			configure: builder =>
			{
				builder.UseSetting("Messaging:RabbitMqHost", rabbitFixture.Hostname);
				builder.UseSetting("Messaging:RabbitMqPort", rabbitFixture.MappedAmqpPort.ToString(CultureInfo.InvariantCulture));
				builder.UseSetting("Messaging:RabbitMqVirtualHost", rabbitVhost);
				builder.UseSetting("Messaging:RabbitMqUser", ScholarPayRabbitMqFixture.Username);
				builder.UseSetting("Messaging:RabbitMqPass", ScholarPayRabbitMqFixture.Password);
				builder.UseSetting("Messaging:OutboxPollIntervalMs", FastOutboxPollMs);
				builder.ConfigureServices(services =>
				{
					services.AddOptions<MassTransitHostOptions>().Configure(o => o.WaitUntilStarted = true);
				});
			});

		var billingTokenSvc = billingFactory.Services.GetRequiredService<JwtTokenService>();
		var familyJwt = billingTokenSvc.IssueToken(
			BillingDemoSeeder.DemoPayerId,
			"Jordan Rivera",
			"jordan.rivera@example.com",
			Roles.Family);
		var familyBillingClient = billingFactory.CreateClient();
		familyBillingClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", familyJwt);

		var recTokenSvc = reconciliationFactory.Services.GetRequiredService<JwtTokenService>();
		var adminJwt = recTokenSvc.IssueToken("adm-001", "Ops Admin", "admin@example.com", Roles.Admin);
		var adminRecClient = reconciliationFactory.CreateClient();
		adminRecClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", adminJwt);

		// 4) Start real Payments.Worker connected to SAME RabbitMQ vhost and real Gateway.Mock via Polly!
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
			.ConfigurePrimaryHttpMessageHandler(() => gatewayFactory.Server.CreateHandler());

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
		workerBuilder.Services.AddOptions<MassTransitHostOptions>().Configure(o => o.WaitUntilStarted = true);

		var workerHost = workerBuilder.Build();
		await workerHost.StartAsync();

		return new FourServiceCluster(
			billingFactory,
			familyBillingClient,
			reconciliationFactory,
			anonRecClient,
			adminRecClient,
			gatewayFactory,
			workerHost);
	}

	private sealed class DeferredDelegatingHandler(Func<HttpMessageHandler> resolver) : HttpMessageHandler
	{
		private HttpMessageInvoker? _invoker;

		protected override Task<HttpResponseMessage> SendAsync(
			HttpRequestMessage request,
			CancellationToken cancellationToken)
		{
			_invoker ??= new HttpMessageInvoker(resolver(), disposeHandler: false);
			return _invoker.SendAsync(request, cancellationToken);
		}
	}

	private sealed class FourServiceCluster(
		WebApplicationFactory<Program> billingFactory,
		HttpClient familyBillingClient,
		WebApplicationFactory<ReconciliationApp::Program> reconciliationFactory,
		HttpClient anonymousReconciliationClient,
		HttpClient adminReconciliationClient,
		WebApplicationFactory<GatewayMockApp::Program> gatewayFactory,
		IHost workerHost) : IAsyncDisposable
	{
		public BillingMongoContext BillingMongo { get; } =
			billingFactory.Services.GetRequiredService<BillingMongoContext>();
		public ReconciliationMongoContext ReconciliationMongo { get; } =
			reconciliationFactory.Services.GetRequiredService<ReconciliationMongoContext>();
		public HttpClient FamilyBillingClient { get; } = familyBillingClient;
		public HttpClient AnonymousReconciliationClient { get; } = anonymousReconciliationClient;
		public HttpClient AdminReconciliationClient { get; } = adminReconciliationClient;

		public async ValueTask DisposeAsync()
		{
			await workerHost.StopAsync();
			workerHost.Dispose();
			FamilyBillingClient.Dispose();
			await billingFactory.DisposeAsync();
			AnonymousReconciliationClient.Dispose();
			AdminReconciliationClient.Dispose();
			await reconciliationFactory.DisposeAsync();
			await gatewayFactory.DisposeAsync();
		}
	}
}
