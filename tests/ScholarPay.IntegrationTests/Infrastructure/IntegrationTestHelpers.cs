using System.Diagnostics;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using MongoDB.Driver;
using ScholarPay.Billing.Api.Domain;
using ScholarPay.Billing.Api.Infrastructure;
using ScholarPay.Shared.Contracts;
using Testcontainers.MongoDb;
using Xunit;

namespace ScholarPay.IntegrationTests.Infrastructure;

[CollectionDefinition(ScholarPayMongoFixture.CollectionName)]
public sealed class ScholarPayMongoTestGroup : ICollectionFixture<ScholarPayMongoFixture>;

public sealed class ScholarPayMongoFixture : IAsyncLifetime
{
	public const string CollectionName = "ScholarPayMongo";

	private readonly MongoDbContainer _mongoContainer = new MongoDbBuilder("mongo:7.0")
		.WithReplicaSet()
		.Build();

	public string ConnectionString => _mongoContainer.GetConnectionString();

	public Task InitializeAsync() => _mongoContainer.StartAsync();

	public async Task DisposeAsync() => await _mongoContainer.DisposeAsync();

	public WebApplicationFactory<Program> CreateIsolatedBillingFactory(
		string? databaseName = null,
		bool skipStartupInitialization = false,
		bool useInMemoryTransport = true,
		bool skipOutboxPublisher = true,
		Action<IWebHostBuilder>? configure = null)
	{
		var resolvedDbName = databaseName ?? $"scholarpay_it_{Guid.NewGuid():N}";

		return new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
		{
			builder.UseSetting("Mongo:ConnectionString", ConnectionString);
			builder.UseSetting("Mongo:DatabaseName", resolvedDbName);
			builder.UseSetting("Mongo:SkipStartupInitialization", skipStartupInitialization ? "true" : "false");
			builder.UseSetting("Messaging:UseInMemoryTransport", useInMemoryTransport ? "true" : "false");
			builder.UseSetting("Messaging:SkipOutboxPublisher", skipOutboxPublisher ? "true" : "false");
			configure?.Invoke(builder);
		});
	}
}

public static class Eventually
{
	private static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(10);
	private const int DefaultPollIntervalMs = 25;

	public static async Task AssertAsync(
		Func<Task<bool>> predicate,
		TimeSpan? timeout = null,
		int pollIntervalMs = DefaultPollIntervalMs,
		string? because = null)
	{
		ArgumentNullException.ThrowIfNull(predicate);

		var effectiveTimeout = timeout ?? DefaultTimeout;
		var startedAt = Stopwatch.GetTimestamp();

		while (Stopwatch.GetElapsedTime(startedAt) < effectiveTimeout)
		{
			if (await predicate())
			{
				return;
			}

			await Task.Delay(pollIntervalMs);
		}

		var finalResult = await predicate();
		finalResult.Should().BeTrue(
			because ?? $"condition did not become true within {effectiveTimeout.TotalSeconds:F1}s");
	}

	public static async Task<T> UntilNotNullAsync<T>(
		Func<Task<T?>> probe,
		TimeSpan? timeout = null,
		int pollIntervalMs = DefaultPollIntervalMs,
		string? because = null)
		where T : class
	{
		ArgumentNullException.ThrowIfNull(probe);

		var effectiveTimeout = timeout ?? DefaultTimeout;
		var startedAt = Stopwatch.GetTimestamp();

		while (Stopwatch.GetElapsedTime(startedAt) < effectiveTimeout)
		{
			var value = await probe();
			if (value is not null)
			{
				return value;
			}

			await Task.Delay(pollIntervalMs);
		}

		var finalValue = await probe();
		finalValue.Should().NotBeNull(
			because ?? $"value remained null after {effectiveTimeout.TotalSeconds:F1}s");
		return finalValue!;
	}
}

public static class LedgerConservationAsserter
{
	private static readonly JsonSerializerOptions WebJsonOptions = new(JsonSerializerDefaults.Web);

	public static async Task AssertConservedAsync(
		BillingMongoContext mongoContext,
		bool requireNoInFlightProcessing = false,
		CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(mongoContext);

		var enrollments = await mongoContext.Enrollments
			.Find(FilterDefinition<StudentEnrollment>.Empty)
			.ToListAsync(cancellationToken);
		var payments = await mongoContext.Payments
			.Find(FilterDefinition<PaymentRecord>.Empty)
			.ToListAsync(cancellationToken);
		var outboxMessages = await mongoContext.OutboxMessages
			.Find(FilterDefinition<OutboxMessage>.Empty)
			.ToListAsync(cancellationToken);

		var paymentsById = payments.ToDictionary(p => p.Id, StringComparer.Ordinal);

		foreach (var payment in payments)
		{
			payment.AmountCents.Should().BeGreaterThan(0, $"payment '{payment.Id}' must be positive integer cents");
			payment.TraceId.Should().NotBeNullOrWhiteSpace($"payment '{payment.Id}' must record a TraceId");
			payment.PaymentMethodLast4.Should().HaveLength(4);
			payment.PaymentMethodLast4.All(char.IsAsciiDigit).Should().BeTrue();
		}

		foreach (var enrollment in enrollments)
		{
			var paidInstallments = enrollment.Installments
				.Where(i => string.Equals(i.Status, InstallmentStatuses.Paid, StringComparison.Ordinal))
				.ToArray();

			var settledPayments = payments
				.Where(p => string.Equals(p.EnrollmentId, enrollment.Id, StringComparison.Ordinal)
					&& string.Equals(p.Status, PaymentStatuses.Settled, StringComparison.Ordinal))
				.ToArray();

			paidInstallments.Sum(i => i.AmountCents).Should().Be(
				settledPayments.Sum(p => p.AmountCents),
				$"enrollment '{enrollment.Id}' paid installments must exactly equal settled payments");

			foreach (var paid in paidInstallments)
			{
				paid.PaidAtUtc.Should().NotBeNull();
				paid.PaymentId.Should().NotBeNullOrWhiteSpace();
				paymentsById.Should().ContainKey(paid.PaymentId!);
				var linkedPayment = paymentsById[paid.PaymentId!];
				linkedPayment.Status.Should().Be(PaymentStatuses.Settled);
				linkedPayment.AmountCents.Should().Be(paid.AmountCents);
			}

			if (requireNoInFlightProcessing)
			{
				enrollment.Installments.Should().NotContain(
					i => string.Equals(i.Status, InstallmentStatuses.Processing, StringComparison.Ordinal),
					$"enrollment '{enrollment.Id}' must have zero stuck Processing locks");
			}
		}

		foreach (var outbox in outboxMessages.Where(m =>
			string.Equals(m.EventType, OutboxMessage.PaymentRequestedEventType, StringComparison.Ordinal)))
		{
			var parsed = JsonSerializer.Deserialize<PaymentRequested>(outbox.PayloadJson, WebJsonOptions);
			parsed.Should().NotBeNull($"outbox message '{outbox.Id}' must contain valid PaymentRequested JSON");
			paymentsById.Should().ContainKey(
				parsed!.PaymentId,
				$"outbox message '{outbox.Id}' must never be orphaned without its PaymentRecord");
		}
	}
}
