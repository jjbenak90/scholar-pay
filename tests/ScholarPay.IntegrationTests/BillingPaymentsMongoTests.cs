using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Driver;
using ScholarPay.Billing.Api.Domain;
using ScholarPay.Billing.Api.Infrastructure;
using ScholarPay.Billing.Api.Models;
using ScholarPay.Shared.Contracts;
using ScholarPay.Shared.Security;
using Testcontainers.MongoDb;
using Xunit;

namespace ScholarPay.IntegrationTests;

public sealed class BillingPaymentsMongoTests : IAsyncLifetime
{
	private readonly MongoDbContainer _mongoContainer = new MongoDbBuilder("mongo:7.0")
		.WithReplicaSet()
		.Build();

	private WebApplicationFactory<Program>? _factory;
	private HttpClient? _client;

	public async Task InitializeAsync()
	{
		await _mongoContainer.StartAsync();

		var databaseName = $"scholarpay_it_{Guid.NewGuid():N}";
		_factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
		{
			builder.UseSetting("Mongo:ConnectionString", _mongoContainer.GetConnectionString());
			builder.UseSetting("Mongo:DatabaseName", databaseName);
			builder.UseSetting("Mongo:SkipStartupInitialization", "false");
			builder.UseSetting("Messaging:UseInMemoryTransport", "true");
			builder.UseSetting("Messaging:SkipOutboxPublisher", "true");
		});

		_client = _factory.CreateClient();
	}

	public async Task DisposeAsync()
	{
		_client?.Dispose();

		if (_factory is not null)
		{
			await _factory.DisposeAsync();
		}

		await _mongoContainer.DisposeAsync();
	}

	[Fact]
	public async Task SubmitPayment_ValidRequest_AtomicallyPersistsPaymentIdempotencyAndOutboxRecords()
	{
		var client = await CreateAuthenticatedClientAsync(Roles.Family);
		var idempotencyKey = $"it-atomic-{Guid.NewGuid():N}";
		var request = new SubmitPaymentRequest(
			BillingDemoSeeder.K12EnrollmentId,
			InstallmentNumber: 1,
			BillingDemoSeeder.DefaultCardToken);

		using var httpRequest = BuildPaymentPost(request, idempotencyKey);
		var response = await client.SendAsync(httpRequest);

		response.StatusCode.Should().Be(HttpStatusCode.Accepted);
		var body = await response.Content.ReadFromJsonAsync<SubmitPaymentResponse>();
		body.Should().NotBeNull();
		body!.Replayed.Should().BeFalse();
		body.Payment.Status.Should().Be(PaymentStatuses.Pending);

		var mongoContext = _factory!.Services.GetRequiredService<BillingMongoContext>();

		var persistedPayment = await mongoContext.Payments
			.Find(p => p.Id == body.Payment.Id)
			.FirstOrDefaultAsync();
		persistedPayment.Should().NotBeNull();
		persistedPayment!.AmountCents.Should().Be(body.Payment.AmountCents);

		var idempotencyRecord = await mongoContext.IdempotencyRecords
			.Find(r => r.IdempotencyKey == idempotencyKey)
			.FirstOrDefaultAsync();
		idempotencyRecord.Should().NotBeNull();
		idempotencyRecord!.PaymentId.Should().Be(body.Payment.Id);

		var outboxMessages = await mongoContext.OutboxMessages
			.Find(m => m.EventType == OutboxMessage.PaymentRequestedEventType)
			.ToListAsync();
		outboxMessages.Should().Contain(m => m.PayloadJson.Contains(body.Payment.Id, StringComparison.Ordinal));

		var enrollment = await mongoContext.Enrollments
			.Find(e => e.Id == BillingDemoSeeder.K12EnrollmentId)
			.FirstAsync();
		var installment = enrollment.Installments.Single(i => i.InstallmentNumber == 1);
		installment.Status.Should().Be(InstallmentStatuses.Processing);
		installment.PaymentId.Should().Be(body.Payment.Id);
	}

	[Fact]
	public async Task SubmitPayment_IdenticalIdempotencyKeyReplay_ReturnsCachedResponseWithoutDuplicateRecords()
	{
		var client = await CreateAuthenticatedClientAsync(Roles.Family);
		var idempotencyKey = $"it-replay-{Guid.NewGuid():N}";
		var request = new SubmitPaymentRequest(
			BillingDemoSeeder.HigherEdEnrollmentId,
			InstallmentNumber: 1,
			BillingDemoSeeder.BackupAchToken);

		using var firstRequest = BuildPaymentPost(request, idempotencyKey);
		var firstResponse = await client.SendAsync(firstRequest);
		firstResponse.StatusCode.Should().Be(HttpStatusCode.Accepted);
		var firstBody = await firstResponse.Content.ReadFromJsonAsync<SubmitPaymentResponse>();

		using var secondRequest = BuildPaymentPost(request, idempotencyKey);
		var secondResponse = await client.SendAsync(secondRequest);
		secondResponse.StatusCode.Should().Be(HttpStatusCode.OK);
		secondResponse.Headers.TryGetValues("X-Idempotent-Replay", out var replayHeader).Should().BeTrue();
		replayHeader.Should().Contain("true");

		var secondBody = await secondResponse.Content.ReadFromJsonAsync<SubmitPaymentResponse>();
		secondBody.Should().NotBeNull();
		secondBody!.Replayed.Should().BeTrue();
		secondBody.Payment.Id.Should().Be(firstBody!.Payment.Id);

		var mongoContext = _factory!.Services.GetRequiredService<BillingMongoContext>();
		var paymentCount = await mongoContext.Payments
			.CountDocumentsAsync(p => p.IdempotencyKey == idempotencyKey);
		paymentCount.Should().Be(1);
	}

	[Fact]
	public async Task SubmitPayment_ReusedIdempotencyKeyWithDifferentPayload_Returns409Conflict()
	{
		var client = await CreateAuthenticatedClientAsync(Roles.Family);
		var idempotencyKey = $"it-conflict-{Guid.NewGuid():N}";

		using var firstRequest = BuildPaymentPost(
			new SubmitPaymentRequest(
				BillingDemoSeeder.K12EnrollmentId,
				InstallmentNumber: 2,
				BillingDemoSeeder.DefaultCardToken),
			idempotencyKey);
		var firstResponse = await client.SendAsync(firstRequest);
		firstResponse.StatusCode.Should().Be(HttpStatusCode.Accepted);

		using var conflictingRequest = BuildPaymentPost(
			new SubmitPaymentRequest(
				BillingDemoSeeder.K12EnrollmentId,
				InstallmentNumber: 3,
				BillingDemoSeeder.DefaultCardToken),
			idempotencyKey);
		var conflictingResponse = await client.SendAsync(conflictingRequest);

		conflictingResponse.StatusCode.Should().Be(HttpStatusCode.Conflict);
	}

	[Fact]
	public async Task SubmitPayment_RawSixteenDigitPan_Returns400BadRequest()
	{
		var client = await CreateAuthenticatedClientAsync(Roles.Family);
		var idempotencyKey = $"it-pan-{Guid.NewGuid():N}";

		using var badRequest = BuildPaymentPost(
			new SubmitPaymentRequest(
				BillingDemoSeeder.HigherEdEnrollmentId,
				InstallmentNumber: 2,
				PaymentMethodToken: "4111111111111111"),
			idempotencyKey);
		var response = await client.SendAsync(badRequest);

		response.StatusCode.Should().Be(HttpStatusCode.BadRequest);

		var mongoContext = _factory!.Services.GetRequiredService<BillingMongoContext>();
		var recordCount = await mongoContext.Payments
			.CountDocumentsAsync(p => p.IdempotencyKey == idempotencyKey);
		recordCount.Should().Be(0);
	}

	private async Task<HttpClient> CreateAuthenticatedClientAsync(string role)
	{
		var tokenResponse = await _client!.PostAsJsonAsync(
			new Uri("/api/auth/demo-token", UriKind.Relative),
			new DemoTokenRequest(role));

		tokenResponse.StatusCode.Should().Be(HttpStatusCode.OK);
		var auth = await tokenResponse.Content.ReadFromJsonAsync<DemoTokenResponse>();
		auth.Should().NotBeNull();

		var authenticatedClient = _factory!.CreateClient();
		authenticatedClient.DefaultRequestHeaders.Authorization =
			new AuthenticationHeaderValue("Bearer", auth!.Token);
		return authenticatedClient;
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
