using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using MassTransit;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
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
[Trait("Category", "Outbox")]
[Collection(ScholarPayMongoFixture.CollectionName)]
public sealed class BillingOutboxPublisherTests(ScholarPayMongoFixture mongoFixture)
{
	private const string FastPollIntervalMs = "100";
	private const int FullBatchStarvationPoisonCount = 20;

	private static readonly JsonSerializerOptions SerializerOptions = new(JsonSerializerDefaults.Web);

	[Fact]
	public async Task OutboxPublisher_PendingMessages_PublishesInStrictChronologicalCreatedAtOrder()
	{
		var stub = new ControllablePublishEndpoint();
		await using var factory = CreateOutboxFactory(stub);
		using var client = factory.CreateClient();
		var mongo = factory.Services.GetRequiredService<BillingMongoContext>();

		// Pause polling while seeding out-of-order timestamps by temporarily making the stub wait,
		// OR seed before host starts — even cleaner: create factory with SkipStartupInitialization=false
		// and insert all 4 messages with distinct CreatedAtUtc in a single InsertManyAsync!
		var baseTime = DateTimeOffset.UtcNow.AddMinutes(-10);
		var seeded = new[]
		{
			MakeOutboxMessage("OUT-ORD-3", "PAY-ORD-3", baseTime.AddSeconds(30)),
			MakeOutboxMessage("OUT-ORD-1", "PAY-ORD-1", baseTime.AddSeconds(10)),
			MakeOutboxMessage("OUT-ORD-4", "PAY-ORD-4", baseTime.AddSeconds(40)),
			MakeOutboxMessage("OUT-ORD-2", "PAY-ORD-2", baseTime.AddSeconds(20)),
		};

		await mongo.OutboxMessages.InsertManyAsync(seeded);

		await Eventually.AssertAsync(
			() => Task.FromResult(stub.PublishedPayments.Count == 4),
			because: "all 4 outbox messages should be published in chronological order");

		stub.PublishedPayments.Select(e => e.PaymentId)
			.Should()
			.ContainInOrder("PAY-ORD-1", "PAY-ORD-2", "PAY-ORD-3", "PAY-ORD-4");

		var stored = await mongo.OutboxMessages
			.Find(FilterDefinition<OutboxMessage>.Empty)
			.ToListAsync();

		stored.Should().HaveCount(4);
		stored.Should().AllSatisfy(m =>
		{
			m.PublishedAtUtc.Should().NotBeNull();
			m.DeadLetteredAtUtc.Should().BeNull();
			m.PublishAttempts.Should().Be(1);
			m.LastError.Should().BeNull();
		});
	}

	[Fact]
	public async Task OutboxPublisher_BrokerDownThenRecovered_BuffersPaymentAndFlushesCleanly_Adr0001Proof()
	{
		var stub = new ControllablePublishEndpoint
		{
			ShouldFailPredicate = _ => true,
			FailureFactory = _ => new MassTransitException("Simulated RabbitMQ broker unreachable"),
		};

		await using var factory = CreateOutboxFactory(stub);
		using var famClient = CreateFamilyClient(factory);
		var mongo = factory.Services.GetRequiredService<BillingMongoContext>();

		// 1) Broker is DOWN, yet POST /api/payments still succeeds (202 Accepted) via MongoDB Transactional Outbox!
		using var request = new HttpRequestMessage(HttpMethod.Post, new Uri("/api/payments", UriKind.Relative))
		{
			Content = JsonContent.Create(new SubmitPaymentRequest(
				BillingDemoSeeder.K12EnrollmentId,
				InstallmentNumber: 1,
				BillingDemoSeeder.DefaultCardToken)),
		};
		request.Headers.Add(HeaderNames.IdempotencyKey, $"adr0001-broker-down-{Guid.NewGuid():N}");

		var response = await famClient.SendAsync(request);
		response.StatusCode.Should().Be(HttpStatusCode.Accepted);
		var payment = (await response.Content.ReadFromJsonAsync<SubmitPaymentResponse>())!.Payment;

		// 2) Confirm at least 1 failed attempt was recorded while broker was unreachable (not dead-lettered yet).
		await Eventually.AssertAsync(async () =>
		{
			var msg = await mongo.OutboxMessages
				.Find(FilterDefinition<OutboxMessage>.Empty)
				.FirstOrDefaultAsync();
			return msg is not null
				&& msg.PublishAttempts >= 1
				&& msg.PublishedAtUtc is null
				&& msg.DeadLetteredAtUtc is null
				&& msg.LastError is not null;
		}, because: "outbox message should record failed attempt while broker is unreachable");

		stub.PublishedPayments.Should().BeEmpty();

		// 3) Restore the broker -> next poll must flush the buffered event cleanly!
		stub.ShouldFailPredicate = _ => false;

		await Eventually.AssertAsync(async () =>
		{
			var msg = await mongo.OutboxMessages
				.Find(FilterDefinition<OutboxMessage>.Empty)
				.FirstOrDefaultAsync();
			return msg is not null && msg.PublishedAtUtc is not null;
		}, because: "restored broker should allow outbox message to flush");

		var publishedMsg = await mongo.OutboxMessages
			.Find(FilterDefinition<OutboxMessage>.Empty)
			.SingleAsync();
		publishedMsg.PublishedAtUtc.Should().NotBeNull();
		publishedMsg.DeadLetteredAtUtc.Should().BeNull();
		publishedMsg.LastError.Should().BeNull();
		publishedMsg.PublishAttempts.Should().BeGreaterThanOrEqualTo(2);

		stub.PublishedPayments.Should().ContainSingle().Which.PaymentId.Should().Be(payment.Id);
	}

	[Theory]
	[InlineData(nameof(PaymentRequested), "null", "null-json-payload")]
	[InlineData(nameof(PaymentRequested), "{not-valid-json", "syntax-corrupted-json")]
	[InlineData("LegacyUnknownEvent", """{"paymentId":"PAY-LEGACY"}""", "unknown-event-type")]
	public async Task OutboxPublisher_PoisonPillPayloadOrUnknownEvent_QuarantinesWithoutStarvingHealthyMessages(
		string eventType,
		string payloadJson,
		string scenarioName)
	{
		var stub = new ControllablePublishEndpoint();
		await using var factory = CreateOutboxFactory(stub);
		using var client = factory.CreateClient();
		var mongo = factory.Services.GetRequiredService<BillingMongoContext>();

		var baseTime = DateTimeOffset.UtcNow.AddMinutes(-5);
		var poison = new OutboxMessage(
			Id: $"OUT-POISON-{scenarioName}",
			EventType: eventType,
			PayloadJson: payloadJson,
			TraceId: "trace-poison",
			CreatedAtUtc: baseTime);
		var healthy = MakeOutboxMessage(
			$"OUT-HEALTHY-{scenarioName}",
			$"PAY-HEALTHY-{scenarioName}",
			baseTime.AddSeconds(5));

		await mongo.OutboxMessages.InsertManyAsync([poison, healthy]);

		await Eventually.AssertAsync(async () =>
		{
			var storedPoison = await mongo.OutboxMessages.Find(m => m.Id == poison.Id).SingleAsync();
			var storedHealthy = await mongo.OutboxMessages.Find(m => m.Id == healthy.Id).SingleAsync();
			return storedPoison.DeadLetteredAtUtc is not null && storedHealthy.PublishedAtUtc is not null;
		}, because: $"poison pill '{scenarioName}' must be quarantined while healthy message publishes");

		var finalPoison = await mongo.OutboxMessages.Find(m => m.Id == poison.Id).SingleAsync();
		finalPoison.PublishedAtUtc.Should().BeNull();
		finalPoison.DeadLetteredAtUtc.Should().NotBeNull();
		finalPoison.PublishAttempts.Should().Be(1);
		finalPoison.LastError.Should().NotBeNullOrWhiteSpace();

		stub.PublishedPayments.Should().ContainSingle()
			.Which.PaymentId.Should().Be($"PAY-HEALTHY-{scenarioName}");
	}

	[Fact]
	public async Task OutboxPublisher_FullBatchOfPersistentFailures_QuarantinesAfterMaxAttemptsAndUnblocksMessage21()
	{
		var stub = new ControllablePublishEndpoint
		{
			ShouldFailPredicate = evt => evt.PaymentId.StartsWith("PAY-BAD-", StringComparison.Ordinal),
			FailureFactory = evt => new InvalidOperationException($"Permanent broker reject for {evt.PaymentId}"),
		};

		await using var factory = CreateOutboxFactory(stub);
		using var client = factory.CreateClient();
		var mongo = factory.Services.GetRequiredService<BillingMongoContext>();

		var baseTime = DateTimeOffset.UtcNow.AddMinutes(-10);

		// Seed 20 older failing messages (an entire OutboxBatchSize window) + 1 newer healthy message (#21).
		// Without B10 quarantine, message #21 would starve forever!
		var docs = Enumerable.Range(1, FullBatchStarvationPoisonCount)
			.Select(i => MakeOutboxMessage($"OUT-BAD-{i:D2}", $"PAY-BAD-{i:D2}", baseTime.AddSeconds(i)))
			.Append(MakeOutboxMessage("OUT-GOOD-21", "PAY-GOOD-21", baseTime.AddSeconds(FullBatchStarvationPoisonCount + 10)))
			.ToArray();

		await mongo.OutboxMessages.InsertManyAsync(docs);

		await Eventually.AssertAsync(async () =>
		{
			var good = await mongo.OutboxMessages.Find(m => m.Id == "OUT-GOOD-21").SingleAsync();
			return good.PublishedAtUtc is not null;
		}, timeout: TimeSpan.FromSeconds(15), because: "quarantining 20 poison pills must unblock healthy message #21");

		var badMessages = await mongo.OutboxMessages
			.Find(m => m.Id != "OUT-GOOD-21")
			.ToListAsync();

		badMessages.Should().HaveCount(FullBatchStarvationPoisonCount);
		badMessages.Should().AllSatisfy(m =>
		{
			m.PublishedAtUtc.Should().BeNull();
			m.DeadLetteredAtUtc.Should().NotBeNull();
			m.PublishAttempts.Should().Be(OutboxMessage.MaxPublishAttempts);
			m.LastError.Should().Contain("Permanent broker reject");
		});

		stub.PublishedPayments.Should().ContainSingle().Which.PaymentId.Should().Be("PAY-GOOD-21");
	}

	[Fact]
	public async Task OutboxPublisher_GracefulShutdownWhilePolling_StopsCleanlyWithoutUnhandledExceptions()
	{
		var stub = new ControllablePublishEndpoint
		{
			ShouldFailPredicate = _ => true,
			FailureFactory = _ => new MassTransitException("Transient broker failure during shutdown test"),
		};

		var factory = CreateOutboxFactory(stub);
		using var client = factory.CreateClient();
		var mongo = factory.Services.GetRequiredService<BillingMongoContext>();

		await mongo.OutboxMessages.InsertOneAsync(
			MakeOutboxMessage("OUT-SHUTDOWN-1", "PAY-SHUTDOWN-1", DateTimeOffset.UtcNow));

		await Eventually.AssertAsync(async () =>
		{
			var doc = await mongo.OutboxMessages.Find(m => m.Id == "OUT-SHUTDOWN-1").SingleAsync();
			return doc.PublishAttempts >= 1;
		});

		var disposeAction = async () => await factory.DisposeAsync();
		await disposeAction.Should().NotThrowAsync();
	}

	private WebApplicationFactory<Program> CreateOutboxFactory(ControllablePublishEndpoint stubEndpoint) =>
		mongoFixture.CreateIsolatedBillingFactory(
			skipOutboxPublisher: false,
			configure: builder =>
			{
				builder.UseSetting("Messaging:OutboxPollIntervalMs", FastPollIntervalMs);
				builder.ConfigureServices(services =>
				{
					services.RemoveAll<IPublishEndpoint>();
					services.AddScoped<IPublishEndpoint>(_ => stubEndpoint);
				});
			});

	private static HttpClient CreateFamilyClient(WebApplicationFactory<Program> factory)
	{
		var tokenService = factory.Services.GetRequiredService<JwtTokenService>();
		var jwt = tokenService.IssueToken(
			BillingDemoSeeder.DemoPayerId,
			"Jordan Rivera",
			"jordan.rivera@example.com",
			Roles.Family);
		var client = factory.CreateClient();
		client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", jwt);
		return client;
	}

	private static OutboxMessage MakeOutboxMessage(string outboxId, string paymentId, DateTimeOffset createdAtUtc)
	{
		var payload = new PaymentRequested(
			PaymentId: paymentId,
			EnrollmentId: BillingDemoSeeder.K12EnrollmentId,
			InstallmentNumber: 1,
			InstitutionId: BillingDemoSeeder.LincolnInstitutionId,
			PayerId: BillingDemoSeeder.DemoPayerId,
			AmountCents: 84_450,
			Currency: CurrencyCodes.Usd,
			PaymentMethodToken: BillingDemoSeeder.DefaultCardToken,
			PaymentMethodLast4: "4242",
			IdempotencyKey: $"idem-{paymentId}",
			TraceId: $"trace-{paymentId}",
			RequestedAtUtc: createdAtUtc);

		return new OutboxMessage(
			Id: outboxId,
			EventType: OutboxMessage.PaymentRequestedEventType,
			PayloadJson: JsonSerializer.Serialize(payload, SerializerOptions),
			TraceId: payload.TraceId,
			CreatedAtUtc: createdAtUtc);
	}

	private sealed class ControllablePublishEndpoint : IPublishEndpoint
	{
		public ConcurrentQueue<PaymentRequested> PublishedPayments { get; } = new();

		public Func<PaymentRequested, bool> ShouldFailPredicate { get; set; } = _ => false;

		public Func<PaymentRequested, Exception> FailureFactory { get; set; } =
			_ => new MassTransitException("Simulated broker failure");

		public ConnectHandle ConnectPublishObserver(IPublishObserver observer) => throw new NotSupportedException();

		public Task Publish<T>(T message, CancellationToken cancellationToken = default)
			where T : class
		{
			if (message is PaymentRequested paymentRequested)
			{
				if (ShouldFailPredicate(paymentRequested))
				{
					throw FailureFactory(paymentRequested);
				}

				PublishedPayments.Enqueue(paymentRequested);
			}

			return Task.CompletedTask;
		}

		public Task Publish<T>(T message, IPipe<PublishContext<T>> publishPipe, CancellationToken cancellationToken = default)
			where T : class => Publish(message, cancellationToken);

		public Task Publish<T>(T message, IPipe<PublishContext> publishPipe, CancellationToken cancellationToken = default)
			where T : class => Publish(message, cancellationToken);

		public Task Publish(object message, CancellationToken cancellationToken = default) =>
			message is PaymentRequested evt ? Publish(evt, cancellationToken) : Task.CompletedTask;

		public Task Publish(object message, IPipe<PublishContext> publishPipe, CancellationToken cancellationToken = default) =>
			Publish(message, cancellationToken);

		public Task Publish(object message, Type messageType, CancellationToken cancellationToken = default) =>
			Publish(message, cancellationToken);

		public Task Publish(object message, Type messageType, IPipe<PublishContext> publishPipe, CancellationToken cancellationToken = default) =>
			Publish(message, cancellationToken);

		public Task Publish<T>(object values, CancellationToken cancellationToken = default)
			where T : class => Task.CompletedTask;

		public Task Publish<T>(object values, IPipe<PublishContext<T>> publishPipe, CancellationToken cancellationToken = default)
			where T : class => Task.CompletedTask;

		public Task Publish<T>(object values, IPipe<PublishContext> publishPipe, CancellationToken cancellationToken = default)
			where T : class => Task.CompletedTask;
	}
}
