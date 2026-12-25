extern alias ReconciliationApp;

using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using MassTransit;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Bson;
using MongoDB.Driver;
using ScholarPay.IntegrationTests.Infrastructure;
using ScholarPay.Shared;
using ScholarPay.Shared.Contracts;
using ScholarPay.Shared.Security;
using Xunit;

using AuditEntry = ReconciliationApp::ScholarPay.Reconciliation.Api.Domain.AuditEntry;
using LedgerEntryStatuses = ReconciliationApp::ScholarPay.Reconciliation.Api.Domain.LedgerEntryStatuses;
using ReconciliationCollectionNames = ReconciliationApp::ScholarPay.Reconciliation.Api.Infrastructure.ReconciliationCollectionNames;
using ReconciliationExceptionStatuses = ReconciliationApp::ScholarPay.Reconciliation.Api.Domain.ReconciliationExceptionStatuses;
using ReconciliationMongoContext = ReconciliationApp::ScholarPay.Reconciliation.Api.Infrastructure.ReconciliationMongoContext;
using WebhookReceiptResponse = ReconciliationApp::ScholarPay.Reconciliation.Api.Controllers.WebhookReceiptResponse;
using WebhookVerificationOptions = ReconciliationApp::ScholarPay.Reconciliation.Api.Services.WebhookVerificationOptions;

namespace ScholarPay.IntegrationTests;

[Collection(ScholarPayMongoFixture.CollectionName)]
public sealed class ReconciliationWebhooksAndLedgerTests(ScholarPayMongoFixture mongoFixture)
{
	private const string TestWebhookSecret = "ScholarPay-Reconciliation-IT-WebhookSecret-2026!";
	private static readonly JsonSerializerOptions SerializerOptions = new(JsonSerializerDefaults.Web);

	[Theory]
	[InlineData("missing-signature", null, false, HttpStatusCode.Unauthorized, 0L)]
	[InlineData("empty-signature", "", false, HttpStatusCode.Unauthorized, 0L)]
	[InlineData("tampered-signature", "sha256=0000000000000000000000000000000000000000000000000000000000000000", false, HttpStatusCode.Unauthorized, 0L)]
	[InlineData("wrong-secret-signature", "WRONG_SECRET", false, HttpStatusCode.Unauthorized, 0L)]
	[InlineData("valid-sig-malformed-json", "VALID_SIG", true, HttpStatusCode.BadRequest, 0L)]
	[InlineData("valid-sig-raw-pan-rejected", "VALID_SIG_PAN", false, HttpStatusCode.BadRequest, 0L)]
	[InlineData("valid-sig-zero-amount", "VALID_SIG_ZERO", false, HttpStatusCode.BadRequest, 0L)]
	[InlineData("valid-sig-accepted-and-deduped", "VALID_SIG_OK", false, HttpStatusCode.Accepted, 1L)]
	public async Task SettlementWebhook_SecurityValidationAndDeduplicationMatrix_EnforcesHmacPciAndIdempotency(
		string scenario,
		string? signatureMode,
		bool malformedJson,
		HttpStatusCode expectedStatus,
		long expectedPersistedCount)
	{
		await using var factory = CreateReconciliationFactory();
		using var client = factory.CreateClient();
		var mongo = factory.Services.GetRequiredService<ReconciliationMongoContext>();

		var webhookId = $"WHK-{Guid.NewGuid().ToString("N")[..8].ToUpperInvariant()}";
		var paymentId = $"PAY-{Guid.NewGuid().ToString("N")[..8].ToUpperInvariant()}";

		var rawBody = signatureMode switch
		{
			_ when malformedJson => "{invalid-json",
			"VALID_SIG_PAN" => MakeSettlementJson(webhookId, paymentId, 84_450, processorNotes: "Card 4111-1111-1111-4242"),
			"VALID_SIG_ZERO" => MakeSettlementJson(webhookId, paymentId, 0),
			_ => MakeSettlementJson(webhookId, paymentId, 84_450),
		};

		string? headerValue = signatureMode switch
		{
			null => null,
			"" => string.Empty,
			"WRONG_SECRET" => WebhookSigner.ComputeSignature(rawBody, "Completely-Wrong-Secret!"),
			"VALID_SIG" or "VALID_SIG_PAN" or "VALID_SIG_ZERO" or "VALID_SIG_OK" =>
				WebhookSigner.ComputeSignature(rawBody, TestWebhookSecret),
			_ => signatureMode,
		};

		using var request = BuildSignedWebhookPost(rawBody, headerValue);
		var response = await client.SendAsync(request);
		response.StatusCode.Should().Be(expectedStatus, scenario);

		if (expectedStatus == HttpStatusCode.Accepted)
		{
			var accepted = await response.Content.ReadFromJsonAsync<WebhookReceiptResponse>();
			accepted.Should().NotBeNull();
			accepted!.WebhookId.Should().Be(webhookId);
			accepted.Duplicate.Should().BeFalse();

			// Exact replay of the same signed webhook must deduplicate via MongoDB _id unique index.
			using var replayRequest = BuildSignedWebhookPost(rawBody, headerValue);
			var replayResponse = await client.SendAsync(replayRequest);
			replayResponse.StatusCode.Should().Be(HttpStatusCode.OK);
			var deduped = await replayResponse.Content.ReadFromJsonAsync<WebhookReceiptResponse>();
			deduped!.Duplicate.Should().BeTrue();
		}

		var persistedCount = await mongo.GatewaySettlements
			.CountDocumentsAsync(s => s.WebhookId == webhookId);
		persistedCount.Should().Be(expectedPersistedCount, scenario);
	}

	[Theory]
	[InlineData("non-dlq-failure", false, 0L)]
	[InlineData("dlq-failure-deduped", true, 1L)]
	public async Task LedgerPaymentFailedConsumer_DlqAndNonDlqMatrix_RecordsLedgerAndDeduplicatesDlqException(
		string scenario,
		bool movedToDlq,
		long expectedExceptionCount)
	{
		await using var factory = CreateReconciliationFactory();
		using var warmClient = factory.CreateClient();
		var mongo = factory.Services.GetRequiredService<ReconciliationMongoContext>();
		var bus = factory.Services.GetRequiredService<IBus>();

		var paymentId = $"PAY-FAIL-{Guid.NewGuid().ToString("N")[..6].ToUpperInvariant()}";
		var nowUtc = DateTimeOffset.UtcNow;
		var evt = new PaymentFailed(
			PaymentId: paymentId,
			EnrollmentId: "ENR-002",
			InstallmentNumber: 1,
			InstitutionId: "INST-HED-HEARTLAND",
			AmountCents: 157_125,
			Currency: CurrencyCodes.Usd,
			ErrorCode: "GATEWAY_503",
			ErrorMessage: "Simulated gateway failure",
			MovedToDlq: movedToDlq,
			TraceId: "trace-fail-matrix",
			FailedAtUtc: nowUtc);

		// Publish twice to verify idempotent upsert + ux_exceptions_dedup_key deduplication.
		await bus.Publish(evt);
		await bus.Publish(evt);

		await Eventually.AssertAsync(async () =>
			(await mongo.LedgerEntries.Find(e => e.PaymentId == paymentId).FirstOrDefaultAsync())?.Status == LedgerEntryStatuses.Failed,
			because: $"{scenario} must persist Failed ledger entry");

		if (expectedExceptionCount > 0)
		{
			await Eventually.AssertAsync(async () =>
				await mongo.Exceptions.CountDocumentsAsync(e => e.PaymentId == paymentId && e.ExceptionType == ExceptionTypes.DlqFailure) == expectedExceptionCount
				&& await mongo.AuditEntries.CountDocumentsAsync(a => a.PaymentId == paymentId) == 1,
				because: $"{scenario} must raise exactly one DLQ_FAILURE exception and immutable audit entry");

			var audits = await mongo.AuditEntries.Find(a => a.PaymentId == paymentId).ToListAsync();
			audits.Should().ContainSingle(a => a.ReasonCode == "GATEWAY_503");
		}
		else
		{
			var count = await mongo.Exceptions.CountDocumentsAsync(e => e.PaymentId == paymentId);
			count.Should().Be(0, scenario);
		}
	}

	[Fact]
	public async Task LedgerConsumersHealthReadinessAndMongoExplain_EnforceNoRegressionAndIxScanOnly()
	{
		await using var factory = CreateReconciliationFactory();
		using var client = factory.CreateClient();
		var mongo = factory.Services.GetRequiredService<ReconciliationMongoContext>();
		var bus = factory.Services.GetRequiredService<IBus>();

		// 1) Health & live MongoDB readiness probes.
		var healthResp = await client.GetAsync(new Uri("/health", UriKind.Relative));
		healthResp.StatusCode.Should().Be(HttpStatusCode.OK);
		(await healthResp.Content.ReadAsStringAsync()).Should().Contain(ServiceNames.ReconciliationApi);

		var readyResp = await client.GetAsync(new Uri("/health/ready", UriKind.Relative));
		readyResp.StatusCode.Should().Be(HttpStatusCode.OK);
		(await readyResp.Content.ReadAsStringAsync()).Should().Contain("mongodb:ok");

		// 2) Succeeded ledger entry must NEVER regress if an out-of-order PaymentFailed arrives later.
		var nowUtc = DateTimeOffset.UtcNow;
		await bus.Publish(new PaymentSucceeded(
			"PAY-NOREG-1", "ENR-001", 1, "INST-K12-LINCOLN", 84_450, CurrencyCodes.Usd, "GW-NOREG-1", "trace-nr1", nowUtc));

		await Eventually.AssertAsync(async () =>
			(await mongo.LedgerEntries.Find(e => e.PaymentId == "PAY-NOREG-1").FirstOrDefaultAsync())?.Status == LedgerEntryStatuses.Succeeded);

		await bus.Publish(new PaymentFailed(
			"PAY-NOREG-1", "ENR-001", 1, "INST-K12-LINCOLN", 84_450, CurrencyCodes.Usd, "GATEWAY_503", "Stale failure", true, "trace-nr1", nowUtc));

		// Publish a sentinel event after the stale failure and wait for it to drain so ordering is deterministic.
		await bus.Publish(new PaymentFailed(
			"PAY-SENTINEL-2", "ENR-002", 1, "INST-HED-HEARTLAND", 157_125, CurrencyCodes.Usd, "GATEWAY_503", "Sentinel", true, "trace-nr2", nowUtc));

		await Eventually.AssertAsync(async () =>
			await mongo.Exceptions.CountDocumentsAsync(e => e.PaymentId == "PAY-SENTINEL-2" && e.ExceptionType == ExceptionTypes.DlqFailure) == 1);

		(await mongo.LedgerEntries.Find(e => e.PaymentId == "PAY-NOREG-1").SingleAsync())
			.Status.Should().Be(LedgerEntryStatuses.Succeeded);
		(await mongo.Exceptions.CountDocumentsAsync(e => e.PaymentId == "PAY-NOREG-1")).Should().Be(0);

		// 3) Seed a signed webhook so gateway_settlements has data, then verify IXSCAN across all 4 collections.
		var rawWebhook = MakeSettlementJson("WHK-IX-1", "PAY-NOREG-1", 84_450);
		var validSig = WebhookSigner.ComputeSignature(rawWebhook, TestWebhookSecret);
		using var webhookPost = BuildSignedWebhookPost(rawWebhook, validSig);
		(await client.SendAsync(webhookPost)).StatusCode.Should().Be(HttpStatusCode.Accepted);

		await AssertQueryUsesIndexScanAsync(
			mongo.Database,
			ReconciliationCollectionNames.LedgerEntries,
			new BsonDocument("Status", LedgerEntryStatuses.Succeeded),
			new BsonDocument("RecordedAtUtc", -1));

		await AssertQueryUsesIndexScanAsync(
			mongo.Database,
			ReconciliationCollectionNames.GatewaySettlements,
			new BsonDocument("PaymentId", "PAY-NOREG-1"),
			new BsonDocument("ReceivedAtUtc", 1));

		await AssertQueryUsesIndexScanAsync(
			mongo.Database,
			ReconciliationCollectionNames.Exceptions,
			new BsonDocument("Status", ReconciliationExceptionStatuses.Open),
			new BsonDocument("RaisedAtUtc", -1));

		await AssertQueryUsesIndexScanAsync(
			mongo.Database,
			ReconciliationCollectionNames.AuditEntries,
			new BsonDocument("PaymentId", "PAY-SENTINEL-2"));
	}

	private WebApplicationFactory<ReconciliationApp::Program> CreateReconciliationFactory()
	{
		var dbName = $"scholarpay_rec_it_{Guid.NewGuid():N}";

		return new WebApplicationFactory<ReconciliationApp::Program>().WithWebHostBuilder(builder =>
		{
			builder.UseSetting("Mongo:ConnectionString", mongoFixture.ConnectionString);
			builder.UseSetting("Mongo:DatabaseName", dbName);
			builder.UseSetting("Mongo:SkipStartupInitialization", "false");
			builder.UseSetting("Messaging:UseInMemoryTransport", "true");
			builder.UseSetting($"{WebhookVerificationOptions.SectionName}:Secret", TestWebhookSecret);
		});
	}

	private static HttpRequestMessage BuildSignedWebhookPost(string rawBody, string? signatureHeader)
	{
		var request = new HttpRequestMessage(HttpMethod.Post, new Uri("/api/webhooks/settlement", UriKind.Relative))
		{
			Content = new StringContent(rawBody, Encoding.UTF8, "application/json"),
		};

		if (signatureHeader is not null)
		{
			request.Headers.Add(HeaderNames.WebhookSignature, signatureHeader);
		}

		return request;
	}

	private static string MakeSettlementJson(
		string webhookId,
		string paymentId,
		long settledAmountCents,
		string? processorNotes = null) =>
		JsonSerializer.Serialize(
			new GatewaySettlementWebhook(
				WebhookId: webhookId,
				GatewayTransactionId: $"GW-{webhookId}",
				PaymentId: paymentId,
				InstitutionId: "INST-K12-LINCOLN",
				SettledAmountCents: settledAmountCents,
				Currency: CurrencyCodes.Usd,
				Status: "Settled",
				SettledAtUtc: DateTimeOffset.UtcNow,
				ProcessorNotes: processorNotes),
			SerializerOptions);

	private static async Task AssertQueryUsesIndexScanAsync(
		IMongoDatabase database,
		string collectionName,
		BsonDocument filter,
		BsonDocument? sort = null)
	{
		var findCmd = new BsonDocument
		{
			["find"] = collectionName,
			["filter"] = filter,
		};

		if (sort is not null)
		{
			findCmd["sort"] = sort;
		}

		var result = await database.RunCommandAsync<BsonDocument>(new BsonDocument
		{
			["explain"] = findCmd,
			["verbosity"] = "executionStats",
		});

		var planJson = result["queryPlanner"]["winningPlan"].ToJson();
		planJson.Should().Contain("IXSCAN", $"'{collectionName}' query must use IXSCAN. Plan: {planJson}");
		planJson.Should().NotContain("COLLSCAN", $"'{collectionName}' query must never COLLSCAN. Plan: {planJson}");
	}
}
