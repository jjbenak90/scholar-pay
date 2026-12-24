using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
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
[Trait("Category", "Concurrency")]
[Collection(ScholarPayMongoFixture.CollectionName)]
public sealed class BillingConcurrencyMongoTests(ScholarPayMongoFixture mongoFixture) : IAsyncLifetime
{
	private const string SecondPayerId = "fam-002";
	private const string SecondPayerEnrollmentId = "ENR-003";
	private const string SecondPayerToken = "tok_card_fam29999";
	private const string IdempotentReplayHeaderName = "X-Idempotent-Replay";
	private const double ConcurrentLoadP95BudgetMs = 5_000;

	private WebApplicationFactory<Program>? _factory;

	public async Task InitializeAsync()
	{
		_factory = mongoFixture.CreateIsolatedBillingFactory();
		using var warmClient = _factory.CreateClient();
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
		if (_factory is not null)
		{
			await _factory.DisposeAsync();
		}
	}

	[Theory]
	[InlineData(2)]
	[InlineData(4)]
	[InlineData(8)]
	public async Task ParallelIdenticalKeyDoubleClick_ProducesSinglePaymentAndDeterministicReplays(int concurrency)
	{
		using var famClient = CreateClientForUser(BillingDemoSeeder.DemoPayerId, Roles.Family);
		var sharedKey = $"race-idem-{concurrency}-{Guid.NewGuid():N}";
		var payload = new SubmitPaymentRequest(
			BillingDemoSeeder.K12EnrollmentId,
			InstallmentNumber: 1,
			BillingDemoSeeder.DefaultCardToken);

		var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

		var tasks = Enumerable.Range(0, concurrency).Select(async _ =>
		{
			await gate.Task;
			using var request = BuildPaymentPost(payload, sharedKey);
			var response = await famClient.SendAsync(request);
			var body = await response.Content.ReadFromJsonAsync<SubmitPaymentResponse>();
			var hasReplayHeader = response.Headers.TryGetValues(IdempotentReplayHeaderName, out var vals)
				&& vals.Contains("true", StringComparer.Ordinal);
			return (response.StatusCode, body, hasReplayHeader);
		}).ToArray();

		gate.SetResult();
		var results = await Task.WhenAll(tasks);

		results.Count(r => r.StatusCode == HttpStatusCode.Accepted).Should().Be(1);
		results.Count(r => r.StatusCode == HttpStatusCode.OK).Should().Be(concurrency - 1);
		results.Where(r => r.StatusCode == HttpStatusCode.Accepted)
			.Should().ContainSingle(r => !r.body!.Replayed && !r.hasReplayHeader);
		results.Where(r => r.StatusCode == HttpStatusCode.OK)
			.Should().AllSatisfy(r =>
			{
				r.body!.Replayed.Should().BeTrue();
				r.hasReplayHeader.Should().BeTrue();
			});

		var distinctPaymentIds = results.Select(r => r.body!.Payment.Id).Distinct(StringComparer.Ordinal).ToArray();
		distinctPaymentIds.Should().ContainSingle();

		var mongo = _factory!.Services.GetRequiredService<BillingMongoContext>();
		(await mongo.Payments.CountDocumentsAsync(FilterDefinition<PaymentRecord>.Empty)).Should().Be(1);
		(await mongo.IdempotencyRecords.CountDocumentsAsync(FilterDefinition<IdempotencyRecord>.Empty)).Should().Be(1);
		(await mongo.OutboxMessages.CountDocumentsAsync(FilterDefinition<OutboxMessage>.Empty)).Should().Be(1);

		await LedgerConservationAsserter.AssertConservedAsync(mongo);
	}

	[Theory]
	[InlineData(2)]
	[InlineData(4)]
	public async Task ParallelDistinctKeysSameInstallment_AtomicallyCommitsOneAndRollsBackLosersWithoutOrphans(
		int concurrency)
	{
		using var famClient = CreateClientForUser(BillingDemoSeeder.DemoPayerId, Roles.Family);
		var payload = new SubmitPaymentRequest(
			BillingDemoSeeder.K12EnrollmentId,
			InstallmentNumber: 1,
			BillingDemoSeeder.DefaultCardToken);

		var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

		var tasks = Enumerable.Range(0, concurrency).Select(async idx =>
		{
			await gate.Task;
			using var request = BuildPaymentPost(payload, $"race-distinct-{idx}-{Guid.NewGuid():N}");
			var response = await famClient.SendAsync(request);
			SubmitPaymentResponse? body = response.StatusCode == HttpStatusCode.Accepted
				? await response.Content.ReadFromJsonAsync<SubmitPaymentResponse>()
				: null;
			return (response.StatusCode, body);
		}).ToArray();

		gate.SetResult();
		var results = await Task.WhenAll(tasks);

		results.Count(r => r.StatusCode == HttpStatusCode.Accepted).Should().Be(1);
		results.Count(r => r.StatusCode == HttpStatusCode.Conflict).Should().Be(concurrency - 1);

		var winningPaymentId = results.Single(r => r.StatusCode == HttpStatusCode.Accepted).body!.Payment.Id;

		// Proves B3 MongoDB ACID transaction rollback: ZERO orphan records from aborted losers!
		var mongo = _factory!.Services.GetRequiredService<BillingMongoContext>();
		var payments = await mongo.Payments.Find(FilterDefinition<PaymentRecord>.Empty).ToListAsync();
		var idempotencyRecords = await mongo.IdempotencyRecords.Find(FilterDefinition<IdempotencyRecord>.Empty).ToListAsync();
		var outboxMessages = await mongo.OutboxMessages.Find(FilterDefinition<OutboxMessage>.Empty).ToListAsync();

		payments.Should().ContainSingle().Which.Id.Should().Be(winningPaymentId);
		idempotencyRecords.Should().ContainSingle().Which.PaymentId.Should().Be(winningPaymentId);
		outboxMessages.Should().ContainSingle();

		var enrollment = await mongo.Enrollments
			.Find(e => e.Id == BillingDemoSeeder.K12EnrollmentId)
			.SingleAsync();
		var installment = enrollment.Installments.Single(i => i.InstallmentNumber == 1);
		installment.Status.Should().Be(InstallmentStatuses.Processing);
		installment.PaymentId.Should().Be(winningPaymentId);

		await LedgerConservationAsserter.AssertConservedAsync(mongo);
	}

	[Fact]
	public async Task FamilyManualPayVsAdminAutopayRace_ExactlyOneWinsWithZeroDoubleCharge()
	{
		using var famClient = CreateClientForUser(BillingDemoSeeder.DemoPayerId, Roles.Family);
		using var adminClient = CreateClientForUser("adm-001", Roles.Admin);

		var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

		var manualPayTask = Task.Run(async () =>
		{
			await gate.Task;
			using var request = BuildPaymentPost(
				new SubmitPaymentRequest(
					BillingDemoSeeder.K12EnrollmentId,
					InstallmentNumber: 1,
					BillingDemoSeeder.DefaultCardToken),
				$"manual-vs-autopay-{Guid.NewGuid():N}");
			return await famClient.SendAsync(request);
		});

		var autopayTask = Task.Run(async () =>
		{
			await gate.Task;
			var response = await adminClient.PostAsync(new Uri("/api/autopay/run", UriKind.Relative), content: null);
			response.StatusCode.Should().Be(HttpStatusCode.OK);
			return (await response.Content.ReadFromJsonAsync<AutopayBatchResult>())!;
		});

		gate.SetResult();
		await Task.WhenAll(manualPayTask, autopayTask);

		using var manualResponse = await manualPayTask;
		var autopayBatch = await autopayTask;

		var manualWon = manualResponse.StatusCode == HttpStatusCode.Accepted;
		var autopayWon = autopayBatch.QueuedCount == 1;

		(manualWon ^ autopayWon).Should().BeTrue(
			$"exactly one of Manual Pay ({manualResponse.StatusCode}) or Autopay (QueuedCount={autopayBatch.QueuedCount}) must win");

		if (autopayWon)
		{
			manualResponse.StatusCode.Should().Be(HttpStatusCode.Conflict);
		}
		else
		{
			autopayBatch.QueuedCount.Should().Be(0);
			autopayBatch.SkippedCount.Should().Be(1);
		}

		var mongo = _factory!.Services.GetRequiredService<BillingMongoContext>();
		(await mongo.Payments.CountDocumentsAsync(FilterDefinition<PaymentRecord>.Empty)).Should().Be(1);
		(await mongo.IdempotencyRecords.CountDocumentsAsync(FilterDefinition<IdempotencyRecord>.Empty)).Should().Be(1);
		(await mongo.OutboxMessages.CountDocumentsAsync(FilterDefinition<OutboxMessage>.Empty)).Should().Be(1);

		await LedgerConservationAsserter.AssertConservedAsync(mongo);
	}

	[Fact]
	public async Task CrossPayerSameIdempotencyKey_TenantsRemainStrictlyIsolated()
	{
		using var fam1Client = CreateClientForUser(BillingDemoSeeder.DemoPayerId, Roles.Family);
		using var fam2Client = CreateClientForUser(SecondPayerId, Roles.Family);

		const string sharedClientKey = "checkout-installment-1";

		var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

		var fam1Task = Task.Run(async () =>
		{
			await gate.Task;
			using var req = BuildPaymentPost(
				new SubmitPaymentRequest(BillingDemoSeeder.K12EnrollmentId, 1, BillingDemoSeeder.DefaultCardToken),
				sharedClientKey);
			return await fam1Client.SendAsync(req);
		});

		var fam2Task = Task.Run(async () =>
		{
			await gate.Task;
			using var req = BuildPaymentPost(
				new SubmitPaymentRequest(SecondPayerEnrollmentId, 1, SecondPayerToken),
				sharedClientKey);
			return await fam2Client.SendAsync(req);
		});

		gate.SetResult();
		await Task.WhenAll(fam1Task, fam2Task);

		using var fam1Resp = await fam1Task;
		using var fam2Resp = await fam2Task;

		fam1Resp.StatusCode.Should().Be(HttpStatusCode.Accepted);
		fam2Resp.StatusCode.Should().Be(HttpStatusCode.Accepted);

		var fam1Body = (await fam1Resp.Content.ReadFromJsonAsync<SubmitPaymentResponse>())!;
		var fam2Body = (await fam2Resp.Content.ReadFromJsonAsync<SubmitPaymentResponse>())!;

		fam1Body.Payment.Id.Should().NotBe(fam2Body.Payment.Id);
		fam1Body.Payment.PayerId.Should().Be(BillingDemoSeeder.DemoPayerId);
		fam2Body.Payment.PayerId.Should().Be(SecondPayerId);

		// Replaying fam-001 returns fam-001's payment (200 OK), while fam-002 reusing key with different payload gets 409.
		using var fam1ReplayReq = BuildPaymentPost(
			new SubmitPaymentRequest(BillingDemoSeeder.K12EnrollmentId, 1, BillingDemoSeeder.DefaultCardToken),
			sharedClientKey);
		var fam1ReplayResp = await fam1Client.SendAsync(fam1ReplayReq);
		fam1ReplayResp.StatusCode.Should().Be(HttpStatusCode.OK);
		(await fam1ReplayResp.Content.ReadFromJsonAsync<SubmitPaymentResponse>())!
			.Payment.Id.Should().Be(fam1Body.Payment.Id);

		using var fam2ConflictReq = BuildPaymentPost(
			new SubmitPaymentRequest(SecondPayerEnrollmentId, 2, SecondPayerToken),
			sharedClientKey);
		(await fam2Client.SendAsync(fam2ConflictReq)).StatusCode.Should().Be(HttpStatusCode.Conflict);

		var mongo = _factory!.Services.GetRequiredService<BillingMongoContext>();
		(await mongo.IdempotencyRecords.CountDocumentsAsync(FilterDefinition<IdempotencyRecord>.Empty)).Should().Be(2);
		await LedgerConservationAsserter.AssertConservedAsync(mongo);
	}

	[Fact]
	public async Task MultiEnrollmentConcurrentLoad_TwelveDistinctInstallmentsSucceedWithinLatencyBudget()
	{
		using var famClient = CreateClientForUser(BillingDemoSeeder.DemoPayerId, Roles.Family);

		// 10 installments on ENR-001 + 2 installments on ENR-002 = 12 distinct concurrent payments.
		var requests = Enumerable.Range(1, 10)
			.Select(n => (EnrollmentId: BillingDemoSeeder.K12EnrollmentId, Installment: n, Token: BillingDemoSeeder.DefaultCardToken))
			.Concat(Enumerable.Range(1, 2)
				.Select(n => (EnrollmentId: BillingDemoSeeder.HigherEdEnrollmentId, Installment: n, Token: BillingDemoSeeder.BackupAchToken)))
			.ToArray();

		var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

		var tasks = requests.Select(async item =>
		{
			await gate.Task;
			var startedAt = Stopwatch.GetTimestamp();
			using var req = BuildPaymentPost(
				new SubmitPaymentRequest(item.EnrollmentId, item.Installment, item.Token),
				$"load-{item.EnrollmentId}-{item.Installment}-{Guid.NewGuid():N}");
			var resp = await famClient.SendAsync(req);
			var elapsedMs = Stopwatch.GetElapsedTime(startedAt).TotalMilliseconds;
			return (resp.StatusCode, elapsedMs);
		}).ToArray();

		gate.SetResult();
		var results = await Task.WhenAll(tasks);

		results.Should().HaveCount(12);
		results.Should().AllSatisfy(r => r.StatusCode.Should().Be(HttpStatusCode.Accepted));

		var sortedLatencies = results.Select(r => r.elapsedMs).OrderBy(ms => ms).ToArray();
		var p95Index = (int)Math.Ceiling(sortedLatencies.Length * 0.95) - 1;
		sortedLatencies[p95Index].Should().BeLessThan(ConcurrentLoadP95BudgetMs);

		var mongo = _factory!.Services.GetRequiredService<BillingMongoContext>();
		(await mongo.Payments.CountDocumentsAsync(FilterDefinition<PaymentRecord>.Empty)).Should().Be(12);
		(await mongo.IdempotencyRecords.CountDocumentsAsync(FilterDefinition<IdempotencyRecord>.Empty)).Should().Be(12);
		(await mongo.OutboxMessages.CountDocumentsAsync(FilterDefinition<OutboxMessage>.Empty)).Should().Be(12);

		await LedgerConservationAsserter.AssertConservedAsync(mongo);
	}

	[Theory]
	[InlineData(InstallmentStatuses.Due, HttpStatusCode.Accepted)]
	[InlineData(InstallmentStatuses.Upcoming, HttpStatusCode.Accepted)]
	[InlineData(InstallmentStatuses.Failed, HttpStatusCode.Accepted)]
	[InlineData(InstallmentStatuses.Processing, HttpStatusCode.Conflict)]
	[InlineData(InstallmentStatuses.Paid, HttpStatusCode.Conflict)]
	public async Task SubmitPayment_InstallmentLifecycleStateMatrix_EnforcesPayableTransitions(
		string initialStatus,
		HttpStatusCode expectedStatus)
	{
		var mongo = _factory!.Services.GetRequiredService<BillingMongoContext>();
		var enrollmentFilter = Builders<StudentEnrollment>.Filter.And(
			Builders<StudentEnrollment>.Filter.Eq(e => e.Id, BillingDemoSeeder.HigherEdEnrollmentId),
			Builders<StudentEnrollment>.Filter.ElemMatch(e => e.Installments, i => i.InstallmentNumber == 2));

		var update = Builders<StudentEnrollment>.Update
			.Set("Installments.$.Status", initialStatus)
			.Set("Installments.$.PaymentId", initialStatus == InstallmentStatuses.Paid ? "PAY-PRIOR" : null)
			.Set("Installments.$.PaidAtUtc", initialStatus == InstallmentStatuses.Paid ? DateTimeOffset.UtcNow : (DateTimeOffset?)null);
		await mongo.Enrollments.UpdateOneAsync(enrollmentFilter, update);

		using var famClient = CreateClientForUser(BillingDemoSeeder.DemoPayerId, Roles.Family);
		using var req = BuildPaymentPost(
			new SubmitPaymentRequest(BillingDemoSeeder.HigherEdEnrollmentId, 2, BillingDemoSeeder.BackupAchToken),
			$"state-{initialStatus}-{Guid.NewGuid():N}");

		var response = await famClient.SendAsync(req);
		response.StatusCode.Should().Be(expectedStatus);

		var expectedCount = expectedStatus == HttpStatusCode.Accepted ? 1L : 0L;
		(await mongo.Payments.CountDocumentsAsync(FilterDefinition<PaymentRecord>.Empty)).Should().Be(expectedCount);
		(await mongo.IdempotencyRecords.CountDocumentsAsync(FilterDefinition<IdempotencyRecord>.Empty)).Should().Be(expectedCount);
		(await mongo.OutboxMessages.CountDocumentsAsync(FilterDefinition<OutboxMessage>.Empty)).Should().Be(expectedCount);
	}

	[Fact]
	public async Task ReplayOriginalIdempotencyKey_AfterPaymentSettledAndInstallmentPaid_ReturnsCached200Ok()
	{
		using var famClient = CreateClientForUser(BillingDemoSeeder.DemoPayerId, Roles.Family);
		var originalKey = $"settled-replay-{Guid.NewGuid():N}";
		var payload = new SubmitPaymentRequest(
			BillingDemoSeeder.HigherEdEnrollmentId,
			InstallmentNumber: 1,
			BillingDemoSeeder.BackupAchToken);

		using var firstReq = BuildPaymentPost(payload, originalKey);
		var firstResp = await famClient.SendAsync(firstReq);
		firstResp.StatusCode.Should().Be(HttpStatusCode.Accepted);
		var createdPayment = (await firstResp.Content.ReadFromJsonAsync<SubmitPaymentResponse>())!.Payment;

		// Simulate settlement completion directly in MongoDB (payment Settled + installment Paid).
		var mongo = _factory!.Services.GetRequiredService<BillingMongoContext>();
		await mongo.Payments.UpdateOneAsync(
			p => p.Id == createdPayment.Id,
			Builders<PaymentRecord>.Update
				.Set(p => p.Status, PaymentStatuses.Settled)
				.Set(p => p.GatewayTransactionId, "GW-SETTLED1"));

		await mongo.Enrollments.UpdateOneAsync(
			Builders<StudentEnrollment>.Filter.And(
				Builders<StudentEnrollment>.Filter.Eq(e => e.Id, BillingDemoSeeder.HigherEdEnrollmentId),
				Builders<StudentEnrollment>.Filter.ElemMatch(e => e.Installments, i => i.InstallmentNumber == 1)),
			Builders<StudentEnrollment>.Update
				.Set("Installments.$.Status", InstallmentStatuses.Paid)
				.Set("Installments.$.PaidAtUtc", DateTimeOffset.UtcNow));

		// Replaying the ORIGINAL Idempotency-Key must still return 200 OK cached replay (NOT 409 InstallmentNotPayable).
		using var replayReq = BuildPaymentPost(payload, originalKey);
		var replayResp = await famClient.SendAsync(replayReq);
		replayResp.StatusCode.Should().Be(HttpStatusCode.OK);
		replayResp.Headers.GetValues(IdempotentReplayHeaderName).Should().Contain("true");

		var replayBody = (await replayResp.Content.ReadFromJsonAsync<SubmitPaymentResponse>())!;
		replayBody.Replayed.Should().BeTrue();
		replayBody.Payment.Id.Should().Be(createdPayment.Id);

		// A brand-new key for the already-Paid installment must be rejected with 409 Conflict.
		using var newKeyReq = BuildPaymentPost(payload, $"after-paid-new-key-{Guid.NewGuid():N}");
		(await famClient.SendAsync(newKeyReq)).StatusCode.Should().Be(HttpStatusCode.Conflict);

		await LedgerConservationAsserter.AssertConservedAsync(mongo, requireNoInFlightProcessing: true);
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
}
