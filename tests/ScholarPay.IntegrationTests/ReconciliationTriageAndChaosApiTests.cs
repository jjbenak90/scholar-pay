extern alias GatewayMockApp;
extern alias ReconciliationApp;

using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using ScholarPay.IntegrationTests.Infrastructure;
using ScholarPay.Shared.Chaos;
using ScholarPay.Shared.Contracts;
using ScholarPay.Shared.Security;
using Xunit;

using AdminChaosController = ReconciliationApp::ScholarPay.Reconciliation.Api.Controllers.AdminChaosController;
using AuditActions = ReconciliationApp::ScholarPay.Reconciliation.Api.Domain.AuditActions;
using AuditEntry = ReconciliationApp::ScholarPay.Reconciliation.Api.Domain.AuditEntry;
using GatewaySettlementRecord = ReconciliationApp::ScholarPay.Reconciliation.Api.Domain.GatewaySettlementRecord;
using LedgerEntry = ReconciliationApp::ScholarPay.Reconciliation.Api.Domain.LedgerEntry;
using LedgerEntryStatuses = ReconciliationApp::ScholarPay.Reconciliation.Api.Domain.LedgerEntryStatuses;
using ReconciliationExceptionRecord = ReconciliationApp::ScholarPay.Reconciliation.Api.Domain.ReconciliationExceptionRecord;
using ReconciliationExceptionStatuses = ReconciliationApp::ScholarPay.Reconciliation.Api.Domain.ReconciliationExceptionStatuses;
using ReconciliationMongoContext = ReconciliationApp::ScholarPay.Reconciliation.Api.Infrastructure.ReconciliationMongoContext;
using ReconciliationSummary = ReconciliationApp::ScholarPay.Reconciliation.Api.Domain.ReconciliationSummary;
using ReconciliationSweepRequest = ReconciliationApp::ScholarPay.Reconciliation.Api.Models.ReconciliationSweepRequest;
using ReconciliationSweepResponse = ReconciliationApp::ScholarPay.Reconciliation.Api.Models.ReconciliationSweepResponse;
using TriageActionRequest = ReconciliationApp::ScholarPay.Reconciliation.Api.Models.TriageActionRequest;

namespace ScholarPay.IntegrationTests;

[Trait("Category", "Integration")]
[Trait("Category", "Reconciliation")]
[Trait("Category", "Security")]
[Collection(ScholarPayMongoFixture.CollectionName)]
public sealed class ReconciliationTriageAndChaosApiTests(ScholarPayMongoFixture mongoFixture)
{
	[Theory]
	[InlineData("GET", "/api/reconciliation/summary")]
	[InlineData("GET", "/api/reconciliation/exceptions")]
	[InlineData("GET", "/api/reconciliation/exceptions/EXC-001")]
	[InlineData("POST", "/api/reconciliation/sweep")]
	[InlineData("POST", "/api/reconciliation/exceptions/EXC-001/resolve")]
	[InlineData("POST", "/api/reconciliation/exceptions/EXC-001/dismiss")]
	[InlineData("POST", "/api/reconciliation/exceptions/EXC-001/replay")]
	[InlineData("GET", "/api/audit")]
	[InlineData("GET", "/api/admin/chaos")]
	[InlineData("PUT", "/api/admin/chaos")]
	[InlineData("POST", "/api/admin/chaos/reset")]
	public async Task AdminOnlyEndpoints_AnonymousAndFamilyCallers_Return401And403(
		string method,
		string path)
	{
		await using var factory = CreateReconciliationFactory();
		using var anonClient = factory.CreateClient();
		using var familyClient = CreateAuthenticatedClient(factory, "fam-001", Roles.Family);

		using var anonReq = BuildJsonRequest(method, path);
		(await anonClient.SendAsync(anonReq)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);

		using var familyReq = BuildJsonRequest(method, path);
		(await familyClient.SendAsync(familyReq)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
	}

	[Theory]
	[InlineData("resolve", "OPS_BANK_MATCHED", HttpStatusCode.OK, ReconciliationExceptionStatuses.Resolved, AuditActions.ExceptionResolved)]
	[InlineData("dismiss", "FALSE_POSITIVE_TEST", HttpStatusCode.OK, ReconciliationExceptionStatuses.Dismissed, AuditActions.ExceptionDismissed)]
	[InlineData("replay", "GATEWAY_RECOVERED", HttpStatusCode.Accepted, ReconciliationExceptionStatuses.Replayed, AuditActions.ExceptionReplayed)]
	public async Task ExceptionTriageLifecycle_EnforcesReasonCodeTransitionsAndImmutableAuditLog(
		string actionSegment,
		string reasonCode,
		HttpStatusCode expectedSuccessCode,
		string expectedStatus,
		string expectedAuditAction)
	{
		await using var factory = CreateReconciliationFactory();
		using var adminClient = CreateAuthenticatedClient(factory, "adm-001", Roles.Admin);
		var mongo = factory.Services.GetRequiredService<ReconciliationMongoContext>();

		var nowUtc = DateTimeOffset.UtcNow;
		await mongo.LedgerEntries.InsertOneAsync(new LedgerEntry(
			PaymentId: "PAY-TRIAGE-1",
			EnrollmentId: "ENR-001",
			InstallmentNumber: 1,
			InstitutionId: "INST-K12-LINCOLN",
			ExpectedAmountCents: 84_450,
			Currency: CurrencyCodes.Usd,
			Status: LedgerEntryStatuses.Succeeded,
			GatewayTransactionId: "GW-TRIAGE-1",
			ErrorCode: null,
			ErrorMessage: null,
			MovedToDlq: false,
			TraceId: "trace-triage-001",
			RecordedAtUtc: nowUtc.AddMinutes(-5)));

		await mongo.GatewaySettlements.InsertOneAsync(new GatewaySettlementRecord(
			WebhookId: "WHK-TRIAGE-1",
			GatewayTransactionId: "GW-TRIAGE-1",
			PaymentId: "PAY-TRIAGE-1",
			InstitutionId: "INST-K12-LINCOLN",
			SettledAmountCents: 84_200,
			Currency: CurrencyCodes.Usd,
			Status: "Settled",
			SettledAtUtc: nowUtc.AddMinutes(-4),
			ReceivedAtUtc: nowUtc.AddMinutes(-4),
			ProcessorNotes: "Drift -250c",
			RawPayloadJson: """{"settledAmountCents":84200}"""));

		// Negative grace period rejected with 400 Bad Request.
		var badSweep = await adminClient.PostAsJsonAsync(
			new Uri("/api/reconciliation/sweep", UriKind.Relative),
			new ReconciliationSweepRequest(GracePeriodSeconds: -5));
		badSweep.StatusCode.Should().Be(HttpStatusCode.BadRequest);

		// Valid sweep raises AMOUNT_MISMATCH (-250 cents) and updates summary.
		var sweepResp = await adminClient.PostAsJsonAsync(
			new Uri("/api/reconciliation/sweep", UriKind.Relative),
			new ReconciliationSweepRequest(GracePeriodSeconds: 0));
		sweepResp.StatusCode.Should().Be(HttpStatusCode.OK);
		var sweep = (await sweepResp.Content.ReadFromJsonAsync<ReconciliationSweepResponse>())!;
		sweep.NewlyRaisedCount.Should().Be(1);
		sweep.Summary.OpenByType[ExceptionTypes.AmountMismatch].Should().Be(1);

		var summary = await adminClient.GetFromJsonAsync<ReconciliationSummary>(
			new Uri("/api/reconciliation/summary", UriKind.Relative));
		summary.Should().NotBeNull();
		summary!.OpenExceptionCount.Should().Be(1);

		var list = (await adminClient.GetFromJsonAsync<IReadOnlyList<ReconciliationExceptionRecord>>(
			new Uri("/api/reconciliation/exceptions?status=Open&paymentId=PAY-TRIAGE-1", UriKind.Relative)))!;
		var exception = list.Should().ContainSingle().Subject;
		exception.DriftAmountCents.Should().Be(-250);

		var fetchedById = await adminClient.GetFromJsonAsync<ReconciliationExceptionRecord>(
			new Uri($"/api/reconciliation/exceptions/{exception.Id}", UriKind.Relative));
		fetchedById!.Id.Should().Be(exception.Id);

		(await adminClient.GetAsync(new Uri("/api/reconciliation/exceptions/EXC-DOES-NOT-EXIST", UriKind.Relative)))
			.StatusCode.Should().Be(HttpStatusCode.NotFound);

		// Blank reason code -> 400 Bad Request.
		var blankReasonResp = await adminClient.PostAsJsonAsync(
			new Uri($"/api/reconciliation/exceptions/{exception.Id}/{actionSegment}", UriKind.Relative),
			new TriageActionRequest("   ", "Missing reason"));
		blankReasonResp.StatusCode.Should().Be(HttpStatusCode.BadRequest);

		// Unknown exception ID -> 404 Not Found.
		var missingExResp = await adminClient.PostAsJsonAsync(
			new Uri($"/api/reconciliation/exceptions/EXC-MISSING/{actionSegment}", UriKind.Relative),
			new TriageActionRequest(reasonCode, "Valid reason"));
		missingExResp.StatusCode.Should().Be(HttpStatusCode.NotFound);

		// Valid triage action succeeds and appends immutable AuditEntry.
		var triageResp = await adminClient.PostAsJsonAsync(
			new Uri($"/api/reconciliation/exceptions/{exception.Id}/{actionSegment}", UriKind.Relative),
			new TriageActionRequest(reasonCode, "Verified in bank portal"));
		triageResp.StatusCode.Should().Be(expectedSuccessCode);

		var updated = (await triageResp.Content.ReadFromJsonAsync<ReconciliationExceptionRecord>())!;
		updated.Status.Should().Be(expectedStatus);
		updated.ResolvedBy.Should().Be("adm-001");
		updated.ResolutionReasonCode.Should().Be(reasonCode);

		// Repeating the same transition must be rejected with 409 Conflict.
		var repeatResp = await adminClient.PostAsJsonAsync(
			new Uri($"/api/reconciliation/exceptions/{exception.Id}/{actionSegment}", UriKind.Relative),
			new TriageActionRequest(reasonCode, "Duplicate triage"));
		repeatResp.StatusCode.Should().Be(HttpStatusCode.Conflict);

		// Verify immutable append-only audit log via GET /api/audit and reject DELETE (405).
		var auditEntries = (await adminClient.GetFromJsonAsync<IReadOnlyList<AuditEntry>>(
			new Uri("/api/audit?paymentId=PAY-TRIAGE-1", UriKind.Relative)))!;
		auditEntries.Should().Contain(a =>
			a.Action == expectedAuditAction
			&& a.Actor == "adm-001"
			&& a.ReasonCode == reasonCode
			&& a.TargetId == exception.Id
			&& !string.IsNullOrWhiteSpace(a.TraceId));

		(await adminClient.DeleteAsync(new Uri("/api/audit", UriKind.Relative)))
			.StatusCode.Should().Be(HttpStatusCode.MethodNotAllowed);
	}

	[Fact]
	public async Task AdminChaosProxy_ProxiesToGatewayMockAuditsChangesAndReturns502WhenDown()
	{
		await using var gatewayFactory = new WebApplicationFactory<GatewayMockApp::Program>();
		using var warmGateway = gatewayFactory.CreateClient();

		await using var recFactory = CreateReconciliationFactory(
			gatewayProxyHandler: gatewayFactory.Server.CreateHandler(),
			gatewayBaseUrl: gatewayFactory.Server.BaseAddress.ToString());
		using var adminClient = CreateAuthenticatedClient(recFactory, "adm-001", Roles.Admin);

		var initial = await adminClient.GetFromJsonAsync<ChaosSettings>(new Uri("/api/admin/chaos", UriKind.Relative));
		initial.Should().NotBeNull();
		initial!.GatewayFailureRatePercent.Should().Be(0);

		var updateResp = await adminClient.PutAsJsonAsync(
			new Uri("/api/admin/chaos", UriKind.Relative),
			new ChaosSettings
			{
				GatewayFailureRatePercent = 40,
				GatewayLatencyMs = 250,
				InjectDuplicateWebhook = true,
				DropSettlementWebhook = false,
				AmountDriftCents = -250,
			});
		updateResp.StatusCode.Should().Be(HttpStatusCode.OK);
		var updated = (await updateResp.Content.ReadFromJsonAsync<ChaosSettings>())!;
		updated.GatewayFailureRatePercent.Should().Be(40);
		updated.UpdatedBy.Should().Be("adm-001");

		// Invalid chaos settings forwarded from Gateway.Mock -> 400 Bad Request.
		var badUpdate = await adminClient.PutAsJsonAsync(
			new Uri("/api/admin/chaos", UriKind.Relative),
			new ChaosSettings { GatewayFailureRatePercent = 999 });
		badUpdate.StatusCode.Should().Be(HttpStatusCode.BadRequest);

		var resetResp = await adminClient.PostAsync(new Uri("/api/admin/chaos/reset", UriKind.Relative), content: null);
		resetResp.StatusCode.Should().Be(HttpStatusCode.OK);
		(await resetResp.Content.ReadFromJsonAsync<ChaosSettings>())!.GatewayFailureRatePercent.Should().Be(0);

		var auditEntries = (await adminClient.GetFromJsonAsync<IReadOnlyList<AuditEntry>>(
			new Uri("/api/audit", UriKind.Relative)))!;
		auditEntries.Count(a => a.Action == AuditActions.ChaosConfigUpdated).Should().Be(2);

		// Verify 502 Bad Gateway when Gateway.Mock is unreachable.
		await using var downFactory = CreateReconciliationFactory(
			gatewayProxyHandler: new ThrowingHttpHandler(),
			gatewayBaseUrl: "http://gateway-down.local/");
		using var downAdmin = CreateAuthenticatedClient(downFactory, "adm-001", Roles.Admin);

		(await downAdmin.GetAsync(new Uri("/api/admin/chaos", UriKind.Relative)))
			.StatusCode.Should().Be(HttpStatusCode.BadGateway);
		(await downAdmin.PutAsJsonAsync(new Uri("/api/admin/chaos", UriKind.Relative), new ChaosSettings()))
			.StatusCode.Should().Be(HttpStatusCode.BadGateway);
		(await downAdmin.PostAsync(new Uri("/api/admin/chaos/reset", UriKind.Relative), content: null))
			.StatusCode.Should().Be(HttpStatusCode.BadGateway);
	}

	private WebApplicationFactory<ReconciliationApp::Program> CreateReconciliationFactory(
		HttpMessageHandler? gatewayProxyHandler = null,
		string? gatewayBaseUrl = null)
	{
		var dbName = $"scholarpay_rec_triage_{Guid.NewGuid():N}";

		return new WebApplicationFactory<ReconciliationApp::Program>().WithWebHostBuilder(builder =>
		{
			builder.UseSetting("Mongo:ConnectionString", mongoFixture.ConnectionString);
			builder.UseSetting("Mongo:DatabaseName", dbName);
			builder.UseSetting("Mongo:SkipStartupInitialization", "false");
			builder.UseSetting("Messaging:UseInMemoryTransport", "true");
			builder.UseSetting("Gateway:BaseUrl", gatewayBaseUrl ?? "http://localhost:5003");

			if (gatewayProxyHandler is not null)
			{
				builder.ConfigureServices(services =>
				{
					services.AddHttpClient(AdminChaosController.GatewayClientName)
						.ConfigurePrimaryHttpMessageHandler(() => gatewayProxyHandler);
				});
			}
		});
	}

	private static HttpClient CreateAuthenticatedClient(
		WebApplicationFactory<ReconciliationApp::Program> factory,
		string userId,
		string role)
	{
		var tokenService = factory.Services.GetRequiredService<JwtTokenService>();
		var jwt = tokenService.IssueToken(userId, $"Test {role}", $"{userId}@example.com", role);
		var client = factory.CreateClient();
		client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", jwt);
		return client;
	}

	private static HttpRequestMessage BuildJsonRequest(string method, string path)
	{
		var request = new HttpRequestMessage(new HttpMethod(method), new Uri(path, UriKind.Relative));
		if (method is "POST" or "PUT")
		{
			request.Content = new StringContent("{}", Encoding.UTF8, "application/json");
		}

		return request;
	}

	private sealed class ThrowingHttpHandler : HttpMessageHandler
	{
		protected override Task<HttpResponseMessage> SendAsync(
			HttpRequestMessage request,
			CancellationToken cancellationToken) =>
			throw new HttpRequestException("Simulated Gateway.Mock unreachable");
	}
}
