using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Tokens;
using MongoDB.Bson;
using MongoDB.Driver;
using ScholarPay.Billing.Api.Domain;
using ScholarPay.Billing.Api.Infrastructure;
using ScholarPay.Billing.Api.Models;
using ScholarPay.IntegrationTests.Infrastructure;
using ScholarPay.Shared.Contracts;
using ScholarPay.Shared.Security;
using Xunit;

namespace ScholarPay.IntegrationTests;

[Trait("Category", "Integration")]
[Trait("Category", "Security")]
[Collection(ScholarPayMongoFixture.CollectionName)]
public sealed class BillingCatalogAndSecurityTests(ScholarPayMongoFixture mongoFixture) : IAsyncLifetime
{
	private const string SecondPayerId = "fam-002";
	private const string SecondPayerEnrollmentId = "ENR-003";
	private const string SecondPayerToken = "tok_card_fam29999";

	private WebApplicationFactory<Program>? _factory;
	private HttpClient? _anonymousClient;

	public async Task InitializeAsync()
	{
		_factory = mongoFixture.CreateIsolatedBillingFactory();
		_anonymousClient = _factory.CreateClient();

		// Seed a second payer (fam-002) directly into MongoDB to verify strict tenant isolation.
		var mongo = _factory.Services.GetRequiredService<BillingMongoContext>();
		var nowUtc = DateTimeOffset.UtcNow;

		await mongo.PaymentMethods.InsertOneAsync(new TokenizedPaymentMethod(
			Id: "PM-FAM2",
			PayerId: SecondPayerId,
			MethodType: PaymentMethodTypes.Card,
			Brand: "Mastercard",
			Token: SecondPayerToken,
			Last4: "9999",
			IsDefault: true,
			AddedAtUtc: nowUtc));

		await mongo.Enrollments.InsertOneAsync(new StudentEnrollment(
			Id: SecondPayerEnrollmentId,
			InstitutionId: BillingDemoSeeder.LincolnInstitutionId,
			PlanTemplateId: BillingDemoSeeder.K12PlanId,
			StudentName: "Noah Kim",
			PayerId: SecondPayerId,
			PayerName: "Sam Kim",
			PayerEmail: "sam.kim@example.com",
			TotalAmountCents: 400_000,
			Currency: CurrencyCodes.Usd,
			AutopayEnabled: false,
			DefaultPaymentMethodToken: SecondPayerToken,
			Installments: InstallmentScheduleCalculator.GenerateSchedule(400_000, 4, nowUtc.AddDays(-2), nowUtc),
			EnrolledAtUtc: nowUtc));
	}

	public async Task DisposeAsync()
	{
		_anonymousClient?.Dispose();
		if (_factory is not null)
		{
			await _factory.DisposeAsync();
		}
	}

	[Theory]
	[InlineData("missing-header")]
	[InlineData("malformed-token")]
	[InlineData("expired-token")]
	[InlineData("wrong-key")]
	[InlineData("wrong-issuer")]
	[InlineData("alg-none")]
	[InlineData("query-access-token-on-rest")]
	public async Task ProtectedEndpoints_InvalidOrMissingAuth_Returns401Unauthorized(string authScenario)
	{
		var jwtOptions = _factory!.Services.GetRequiredService<JwtOptions>();
		var validJwt = _factory.Services.GetRequiredService<JwtTokenService>()
			.IssueToken(BillingDemoSeeder.DemoPayerId, "Jordan", "jordan@example.com", Roles.Family);

		var path = authScenario == "query-access-token-on-rest"
			? $"/api/enrollments?access_token={Uri.EscapeDataString(validJwt)}"
			: "/api/enrollments";

		using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(path, UriKind.Relative));

		switch (authScenario)
		{
			case "malformed-token":
				request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", "not.a.jwt");
				break;
			case "expired-token":
				var expiredHandler = new JwtSecurityTokenHandler();
				var expiredCreds = new SigningCredentials(
					new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwtOptions.SigningKey)),
					SecurityAlgorithms.HmacSha256);
				var expiredJwt = expiredHandler.WriteToken(new JwtSecurityToken(
					issuer: jwtOptions.Issuer,
					audience: jwtOptions.Audience,
					notBefore: DateTime.UtcNow.AddMinutes(-30),
					expires: DateTime.UtcNow.AddMinutes(-5),
					signingCredentials: expiredCreds));
				request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", expiredJwt);
				break;
			case "wrong-key":
				var wrongKeySvc = new JwtTokenService(new JwtOptions
				{
					Issuer = jwtOptions.Issuer,
					Audience = jwtOptions.Audience,
					SigningKey = "CompletelyDifferent-SigningKey-32BytesMin-2026!",
				});
				request.Headers.Authorization = new AuthenticationHeaderValue(
					"Bearer",
					wrongKeySvc.IssueToken("fam-001", "Jordan", "j@e.com", Roles.Family));
				break;
			case "wrong-issuer":
				var wrongIssSvc = new JwtTokenService(new JwtOptions
				{
					Issuer = "Evil.Issuer",
					Audience = jwtOptions.Audience,
					SigningKey = jwtOptions.SigningKey,
				});
				request.Headers.Authorization = new AuthenticationHeaderValue(
					"Bearer",
					wrongIssSvc.IssueToken("fam-001", "Jordan", "j@e.com", Roles.Family));
				break;
			case "alg-none":
				var hdr = Base64UrlEncoder.Encode("""{"alg":"none","typ":"JWT"}""");
				var pay = Base64UrlEncoder.Encode(
					$$"""{"sub":"adm-001","iss":"{{jwtOptions.Issuer}}","aud":"{{jwtOptions.Audience}}","exp":{{DateTimeOffset.UtcNow.AddHours(1).ToUnixTimeSeconds()}}}""");
				request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", $"{hdr}.{pay}.");
				break;
		}

		var response = await _anonymousClient!.SendAsync(request);

		response.StatusCode.Should().Be(HttpStatusCode.Unauthorized, authScenario);
	}

	[Fact]
	public async Task RbacAndCrossPayerIsolation_BlocksPrivilegeEscalationAndCrossTenantCardTheft()
	{
		using var fam1Client = CreateClientForUser(BillingDemoSeeder.DemoPayerId, Roles.Family);
		using var fam2Client = CreateClientForUser(SecondPayerId, Roles.Family);
		using var adminClient = CreateClientForUser("adm-001", Roles.Admin);

		// 1) Family cannot call Admin-only endpoints (403)
		var famCreatePlan = await fam1Client.PostAsJsonAsync(
			new Uri("/api/plans", UriKind.Relative),
			new CreatePlanTemplateRequest(BillingDemoSeeder.LincolnInstitutionId, "Denied", "Desc", 100_000, 0, 4, true));
		famCreatePlan.StatusCode.Should().Be(HttpStatusCode.Forbidden);

		var famAutopayRun = await fam1Client.PostAsync(new Uri("/api/autopay/run", UriKind.Relative), content: null);
		famAutopayRun.StatusCode.Should().Be(HttpStatusCode.Forbidden);

		// 2) Cross-payer enrollment visibility isolation
		var fam2Enrollments = await fam2Client.GetFromJsonAsync<IReadOnlyList<StudentEnrollment>>(
			new Uri("/api/enrollments", UriKind.Relative));
		fam2Enrollments.Should().ContainSingle().Which.Id.Should().Be(SecondPayerEnrollmentId);

		var adminEnrollments = await adminClient.GetFromJsonAsync<IReadOnlyList<StudentEnrollment>>(
			new Uri("/api/enrollments", UriKind.Relative));
		adminEnrollments.Should().HaveCount(3);

		// 3) fam-001 creates a payment; fam-002 cannot read it (403)
		using var fam1PayReq = BuildPaymentPost(
			new SubmitPaymentRequest(BillingDemoSeeder.K12EnrollmentId, 1, BillingDemoSeeder.DefaultCardToken),
			$"iso-fam1-{Guid.NewGuid():N}");
		var fam1PayResp = await fam1Client.SendAsync(fam1PayReq);
		fam1PayResp.StatusCode.Should().Be(HttpStatusCode.Accepted);
		var fam1Payment = (await fam1PayResp.Content.ReadFromJsonAsync<SubmitPaymentResponse>())!.Payment;

		var fam2ReadFam1Payment = await fam2Client.GetAsync(new Uri($"/api/payments/{fam1Payment.Id}", UriKind.Relative));
		fam2ReadFam1Payment.StatusCode.Should().Be(HttpStatusCode.Forbidden);

		// 4) fam-002 cannot modify fam-001's enrollment or pay on fam-001's enrollment (403)
		var fam2PatchFam1 = await fam2Client.PatchAsJsonAsync(
			new Uri($"/api/enrollments/{BillingDemoSeeder.K12EnrollmentId}/autopay", UriKind.Relative),
			new UpdateAutopayRequest(false, null));
		fam2PatchFam1.StatusCode.Should().Be(HttpStatusCode.Forbidden);

		using var fam2PayFam1 = BuildPaymentPost(
			new SubmitPaymentRequest(BillingDemoSeeder.K12EnrollmentId, 2, SecondPayerToken),
			$"iso-cross-enr-{Guid.NewGuid():N}");
		(await fam2Client.SendAsync(fam2PayFam1)).StatusCode.Should().Be(HttpStatusCode.Forbidden);

		// 5) Critical B2 (OWASP API1 IDOR): fam-002 CANNOT charge or attach fam-001's saved card token on fam-002's own enrollment!
		using var cardTheftPayment = BuildPaymentPost(
			new SubmitPaymentRequest(SecondPayerEnrollmentId, 1, BillingDemoSeeder.DefaultCardToken),
			$"iso-card-theft-{Guid.NewGuid():N}");
		var cardTheftResponse = await fam2Client.SendAsync(cardTheftPayment);
		cardTheftResponse.StatusCode.Should().Be(HttpStatusCode.Forbidden);

		var cardTheftAutopay = await fam2Client.PatchAsJsonAsync(
			new Uri($"/api/enrollments/{SecondPayerEnrollmentId}/autopay", UriKind.Relative),
			new UpdateAutopayRequest(true, BillingDemoSeeder.DefaultCardToken));
		cardTheftAutopay.StatusCode.Should().Be(HttpStatusCode.Forbidden);
	}

	[Theory]
	[InlineData("4111111111111111")]
	[InlineData("4111-1111-1111-4242")]
	public async Task PciRawPanSweep_AllMutatingEndpoints_RejectRawPanAndNeverPersistToMongo(string rawPan)
	{
		using var famClient = CreateClientForUser(BillingDemoSeeder.DemoPayerId, Roles.Family);

		// 1) POST /api/payment-methods
		var pmResponse = await famClient.PostAsJsonAsync(
			new Uri("/api/payment-methods", UriKind.Relative),
			new CreatePaymentMethodRequest(PaymentMethodTypes.Card, "Visa", rawPan, "4242", false));
		pmResponse.StatusCode.Should().Be(HttpStatusCode.BadRequest);

		// 2) PATCH /api/enrollments/{id}/autopay with autopayEnabled = true
		var autopayTrue = await famClient.PatchAsJsonAsync(
			new Uri($"/api/enrollments/{BillingDemoSeeder.HigherEdEnrollmentId}/autopay", UriKind.Relative),
			new UpdateAutopayRequest(true, rawPan));
		autopayTrue.StatusCode.Should().Be(HttpStatusCode.BadRequest);

		// 3) PATCH /api/enrollments/{id}/autopay with autopayEnabled = false (directly proves B1 PCI fix!)
		var autopayFalse = await famClient.PatchAsJsonAsync(
			new Uri($"/api/enrollments/{BillingDemoSeeder.HigherEdEnrollmentId}/autopay", UriKind.Relative),
			new UpdateAutopayRequest(false, rawPan));
		autopayFalse.StatusCode.Should().Be(HttpStatusCode.BadRequest);

		// 4) POST /api/payments
		using var payReq = BuildPaymentPost(
			new SubmitPaymentRequest(BillingDemoSeeder.HigherEdEnrollmentId, 1, rawPan),
			$"pci-pan-{Guid.NewGuid():N}");
		(await famClient.SendAsync(payReq)).StatusCode.Should().Be(HttpStatusCode.BadRequest);

		// Verify MongoDB contains ZERO persisted occurrences of the raw PAN.
		var mongo = _factory!.Services.GetRequiredService<BillingMongoContext>();
		(await mongo.PaymentMethods.CountDocumentsAsync(m => m.Token == rawPan)).Should().Be(0);
		(await mongo.Enrollments.CountDocumentsAsync(e => e.DefaultPaymentMethodToken == rawPan)).Should().Be(0);
		(await mongo.Payments.CountDocumentsAsync(p => p.PaymentMethodToken == rawPan)).Should().Be(0);
	}

	[Theory]
	[InlineData("""{"$ne":""}""")]
	[InlineData("""{"$gt":""}""")]
	[InlineData("ENR-001' OR 1=1")]
	public async Task OwaspAndProtocolHygiene_NoSqlOperatorInjectionAndBadProtocol_HandledSafely(string adversarialInput)
	{
		using var famClient = CreateClientForUser(BillingDemoSeeder.DemoPayerId, Roles.Family);

		var encoded = Uri.EscapeDataString(adversarialInput);

		var plansResp = await famClient.GetAsync(new Uri($"/api/plans?institutionId={encoded}", UriKind.Relative));
		plansResp.StatusCode.Should().Be(HttpStatusCode.OK);
		(await plansResp.Content.ReadFromJsonAsync<IReadOnlyList<PaymentPlanTemplate>>()).Should().BeEmpty();

		var paymentsResp = await famClient.GetAsync(new Uri($"/api/payments?enrollmentId={encoded}", UriKind.Relative));
		paymentsResp.StatusCode.Should().Be(HttpStatusCode.OK);
		(await paymentsResp.Content.ReadFromJsonAsync<IReadOnlyList<PaymentRecord>>()).Should().BeEmpty();

		var byIdResp = await famClient.GetAsync(new Uri($"/api/payments/{encoded}", UriKind.Relative));
		byIdResp.StatusCode.Should().Be(HttpStatusCode.NotFound);

		// Protocol checks: missing Content-Type -> 415, unsupported verb -> 405, wrong-case role -> 400
		using var noContentType = new HttpRequestMessage(HttpMethod.Post, new Uri("/api/auth/demo-token", UriKind.Relative))
		{
			Content = new StringContent("""{"role":"Family"}""", Encoding.UTF8, "text/plain"),
		};
		(await _anonymousClient!.SendAsync(noContentType)).StatusCode.Should().Be(HttpStatusCode.UnsupportedMediaType);

		(await famClient.DeleteAsync(new Uri("/api/institutions", UriKind.Relative)))
			.StatusCode.Should().Be(HttpStatusCode.MethodNotAllowed);

		(await _anonymousClient.PostAsJsonAsync(
			new Uri("/api/auth/demo-token", UriKind.Relative),
			new DemoTokenRequest("family"))).StatusCode.Should().Be(HttpStatusCode.BadRequest);
	}

	[Fact]
	public async Task CatalogPaymentMethodsAutopayAndReadiness_FullHappyAndEdgeLifecycle()
	{
		using var famClient = CreateClientForUser(BillingDemoSeeder.DemoPayerId, Roles.Family);
		using var adminClient = CreateClientForUser("adm-001", Roles.Admin);

		// 1) Live MongoDB readiness probe returns 200 OK
		var readyResp = await _anonymousClient!.GetAsync(new Uri("/health/ready", UriKind.Relative));
		readyResp.StatusCode.Should().Be(HttpStatusCode.OK);
		(await readyResp.Content.ReadAsStringAsync()).Should().Contain("mongodb:ok");

		// 2) Institutions & plans CRUD
		var institutions = await famClient.GetFromJsonAsync<IReadOnlyList<Institution>>(
			new Uri("/api/institutions", UriKind.Relative));
		institutions.Should().HaveCount(2);

		var filteredPlans = await famClient.GetFromJsonAsync<IReadOnlyList<PaymentPlanTemplate>>(
			new Uri($"/api/plans?institutionId={BillingDemoSeeder.LincolnInstitutionId}", UriKind.Relative));
		filteredPlans.Should().ContainSingle().Which.Id.Should().Be(BillingDemoSeeder.K12PlanId);

		var newPlanResp = await adminClient.PostAsJsonAsync(
			new Uri("/api/plans", UriKind.Relative),
			new CreatePlanTemplateRequest(BillingDemoSeeder.LincolnInstitutionId, "Summer 3-Month", "Camp", 90_000, 1_500, 3, true));
		newPlanResp.StatusCode.Should().Be(HttpStatusCode.Created);
		newPlanResp.Headers.Location.Should().NotBeNull();

		var unknownInstPlan = await adminClient.PostAsJsonAsync(
			new Uri("/api/plans", UriKind.Relative),
			new CreatePlanTemplateRequest("INST-DOES-NOT-EXIST", "Bad", "Desc", 90_000, 0, 3, true));
		unknownInstPlan.StatusCode.Should().Be(HttpStatusCode.NotFound);

		// 3) B11 fix: duplicate payment method with isDefault=true returns 409 AND preserves PM-001 as default!
		var dupDefaultResp = await famClient.PostAsJsonAsync(
			new Uri("/api/payment-methods", UriKind.Relative),
			new CreatePaymentMethodRequest(PaymentMethodTypes.Ach, "Duplicate ACH", BillingDemoSeeder.BackupAchToken, "9911", IsDefault: true));
		dupDefaultResp.StatusCode.Should().Be(HttpStatusCode.Conflict);

		var methodsAfterConflict = await famClient.GetFromJsonAsync<IReadOnlyList<TokenizedPaymentMethod>>(
			new Uri("/api/payment-methods", UriKind.Relative));
		methodsAfterConflict.Should().ContainSingle(m => m.IsDefault && m.Token == BillingDemoSeeder.DefaultCardToken);

		// Adding a genuinely new default method returns 201 and switches default atomically
		var newDefaultResp = await famClient.PostAsJsonAsync(
			new Uri("/api/payment-methods", UriKind.Relative),
			new CreatePaymentMethodRequest(PaymentMethodTypes.Card, "Amex", "tok_card_new5555", "5555", IsDefault: true));
		newDefaultResp.StatusCode.Should().Be(HttpStatusCode.Created);
		newDefaultResp.Headers.Location.Should().NotBeNull();

		var methodsAfterSwitch = await famClient.GetFromJsonAsync<IReadOnlyList<TokenizedPaymentMethod>>(
			new Uri("/api/payment-methods", UriKind.Relative));
		methodsAfterSwitch.Should().ContainSingle(m => m.IsDefault && m.Token == "tok_card_new5555");

		// 4) Payment headers contract (Location on 202, no replay header; X-Idempotent-Replay on whitespace-trimmed replay)
		var baseKey = $"hdr-norm-{Guid.NewGuid():N}";
		using var firstPay = BuildPaymentPost(
			new SubmitPaymentRequest(BillingDemoSeeder.HigherEdEnrollmentId, 1, BillingDemoSeeder.BackupAchToken),
			baseKey);
		var firstResp = await famClient.SendAsync(firstPay);
		firstResp.StatusCode.Should().Be(HttpStatusCode.Accepted);
		firstResp.Headers.Location.Should().NotBeNull();
		firstResp.Headers.Contains("X-Idempotent-Replay").Should().BeFalse();

		using var paddedReplay = BuildPaymentPost(
			new SubmitPaymentRequest(BillingDemoSeeder.HigherEdEnrollmentId, 1, BillingDemoSeeder.BackupAchToken),
			$"  {baseKey}  ");
		var replayResp = await famClient.SendAsync(paddedReplay);
		replayResp.StatusCode.Should().Be(HttpStatusCode.OK);
		replayResp.Headers.GetValues("X-Idempotent-Replay").Should().Contain("true");

		// 5) Autopay idempotency: first run queues Due Autopay enrollment (ENR-001), second run queues 0
		var firstAutopay = await adminClient.PostAsync(new Uri("/api/autopay/run", UriKind.Relative), content: null);
		firstAutopay.StatusCode.Should().Be(HttpStatusCode.OK);
		var firstBatch = await firstAutopay.Content.ReadFromJsonAsync<AutopayBatchResult>();
		firstBatch!.QueuedCount.Should().Be(1);
		firstBatch.PaymentIds.Should().ContainSingle();

		var secondAutopay = await adminClient.PostAsync(new Uri("/api/autopay/run", UriKind.Relative), content: null);
		secondAutopay.StatusCode.Should().Be(HttpStatusCode.OK);
		var secondBatch = await secondAutopay.Content.ReadFromJsonAsync<AutopayBatchResult>();
		secondBatch!.QueuedCount.Should().Be(0);
	}

	[Fact]
	public async Task MongoStartupIndexesAndQueryPlans_ConcurrentSeedSafeAndAllHotQueriesUseIxScan()
	{
		// 1) B12 fix: 4 concurrent replicas seeding a fresh empty DB must not crash and must create exact counts.
		var freshDbName = $"scholarpay_seed_race_{Guid.NewGuid():N}";
		using var freshFactory = mongoFixture.CreateIsolatedBillingFactory(
			databaseName: freshDbName,
			skipStartupInitialization: true);
		var freshMongo = freshFactory.Services.GetRequiredService<BillingMongoContext>();
		var freshSeeder = freshFactory.Services.GetRequiredService<BillingDemoSeeder>();

		await freshMongo.EnsureIndexesAsync();
		await freshMongo.EnsureIndexesAsync(); // Idempotent double index creation.

		await Task.WhenAll(
			Enumerable.Range(0, 4).Select(_ => freshSeeder.SeedAsync()));

		(await freshMongo.Institutions.CountDocumentsAsync(FilterDefinition<Institution>.Empty)).Should().Be(2);
		(await freshMongo.PaymentPlans.CountDocumentsAsync(FilterDefinition<PaymentPlanTemplate>.Empty)).Should().Be(2);
		(await freshMongo.Enrollments.CountDocumentsAsync(FilterDefinition<StudentEnrollment>.Empty)).Should().Be(2);
		(await freshMongo.PaymentMethods.CountDocumentsAsync(FilterDefinition<TokenizedPaymentMethod>.Empty)).Should().Be(2);

		// 2) Verify exact named indexes exist across all critical collections.
		var idempotencyIndexes = await GetIndexNamesAsync(freshMongo.IdempotencyRecords);
		idempotencyIndexes.Should().Contain(["ux_idempotency_payer_key", "ux_idempotency_payer_key_hash"]);

		var outboxIndexes = await GetIndexNamesAsync(freshMongo.OutboxMessages);
		outboxIndexes.Should().Contain("ix_outbox_unpublished");

		var paymentIndexes = await GetIndexNamesAsync(freshMongo.Payments);
		paymentIndexes.Should().Contain(["ix_payments_enrollment_installment", "ix_payments_created_desc"]);

		var enrollmentIndexes = await GetIndexNamesAsync(freshMongo.Enrollments);
		enrollmentIndexes.Should().Contain(["ix_enrollments_payer", "ix_enrollments_institution"]);

		var pmIndexes = await GetIndexNamesAsync(freshMongo.PaymentMethods);
		pmIndexes.Should().Contain("ux_payment_methods_payer_token");

		// 3) MongoDB explain("executionStats"): prove ALL 4 hot-path queries use IXSCAN (NEVER COLLSCAN)!
		await AssertQueryUsesIndexScanAsync(
			freshMongo.Database,
			BillingCollectionNames.IdempotencyRecords,
			new BsonDocument
			{
				["PayerId"] = BillingDemoSeeder.DemoPayerId,
				["IdempotencyKey"] = "lookup-key",
			});

		await AssertQueryUsesIndexScanAsync(
			freshMongo.Database,
			BillingCollectionNames.OutboxMessages,
			new BsonDocument
			{
				["PublishedAtUtc"] = BsonNull.Value,
				["DeadLetteredAtUtc"] = BsonNull.Value,
			},
			new BsonDocument("CreatedAtUtc", 1));

		await AssertQueryUsesIndexScanAsync(
			freshMongo.Database,
			BillingCollectionNames.Enrollments,
			new BsonDocument("PayerId", BillingDemoSeeder.DemoPayerId));

		await AssertQueryUsesIndexScanAsync(
			freshMongo.Database,
			BillingCollectionNames.Payments,
			new BsonDocument
			{
				["EnrollmentId"] = BillingDemoSeeder.K12EnrollmentId,
				["InstallmentNumber"] = 1,
			});
	}

	private HttpClient CreateClientForUser(string userId, string role)
	{
		var tokenService = _factory!.Services.GetRequiredService<JwtTokenService>();
		var jwt = tokenService.IssueToken(userId, $"Test {role}", $"{userId}@example.com", role);
		var client = _factory.CreateClient();
		client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", jwt);
		return client;
	}

	private static HttpRequestMessage BuildPaymentPost(SubmitPaymentRequest payload, string idempotencyKey)
	{
		var message = new HttpRequestMessage(HttpMethod.Post, new Uri("/api/payments", UriKind.Relative))
		{
			Content = JsonContent.Create(payload),
		};
		message.Headers.Add(HeaderNames.IdempotencyKey, idempotencyKey);
		return message;
	}

	private static async Task<string[]> GetIndexNamesAsync<T>(IMongoCollection<T> collection)
	{
		using var cursor = await collection.Indexes.ListAsync();
		var docs = await cursor.ToListAsync();
		return docs.Select(d => d["name"].AsString).ToArray();
	}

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

		var explainCmd = new BsonDocument
		{
			["explain"] = findCmd,
			["verbosity"] = "executionStats",
		};

		var result = await database.RunCommandAsync<BsonDocument>(explainCmd);
		var winningPlanJson = result["queryPlanner"]["winningPlan"].ToJson();

		winningPlanJson.Should().Contain(
			"IXSCAN",
			$"hot-path query on '{collectionName}' must use an index scan (IXSCAN). Plan: {winningPlanJson}");
		winningPlanJson.Should().NotContain(
			"COLLSCAN",
			$"hot-path query on '{collectionName}' must NEVER fall back to a full collection scan (COLLSCAN). Plan: {winningPlanJson}");
	}
}
