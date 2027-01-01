using System.Collections.Concurrent;
using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using MassTransit;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Tokens;
using MongoDB.Driver;
using ScholarPay.Billing.Api.Domain;
using ScholarPay.Billing.Api.Hubs;
using ScholarPay.Billing.Api.Hubs.Abstractions;
using ScholarPay.Billing.Api.Infrastructure;
using ScholarPay.IntegrationTests.Infrastructure;
using ScholarPay.Shared.Contracts;
using ScholarPay.Shared.Security;
using Xunit;

namespace ScholarPay.IntegrationTests;

[Trait("Category", "Integration")]
[Trait("Category", "SignalR")]
[Collection(ScholarPayMongoFixture.CollectionName)]
public sealed class BillingSignalRHubTests(ScholarPayMongoFixture mongoFixture) : IAsyncLifetime
{
	private const string SecondPayerId = "fam-002";
	private const string AdminUserId = "adm-001";
	private const string GatewayTxId = "GW-HUBTEST01";
	private const string NoEventQuietWindowMsLabel = "quiet-window";
	private const int NoEventQuietWindowMs = 250;

	private static readonly JsonSerializerOptions SerializerOptions = new(JsonSerializerDefaults.Web);

	private WebApplicationFactory<Program>? _factory;

	public Task InitializeAsync()
	{
		_factory = mongoFixture.CreateIsolatedBillingFactory();
		using var warmClient = _factory.CreateClient();
		return Task.CompletedTask;
	}

	public async Task DisposeAsync()
	{
		if (_factory is not null)
		{
			await _factory.DisposeAsync();
		}
	}

	[Theory]
	[InlineData("no-auth", false)]
	[InlineData("malformed-query-token", false)]
	[InlineData("expired-query-token", false)]
	[InlineData("valid-family-query-token", true)]
	[InlineData("valid-admin-bearer-header", true)]
	public async Task SignalRHub_AuthAndQueryStringTokenMatrix_EnforcesJwtAndSupportsAccessTokenOnHubPath(
		string authScenario,
		bool expectConnected)
	{
		var tokenService = _factory!.Services.GetRequiredService<JwtTokenService>();
		var jwtOptions = _factory.Services.GetRequiredService<JwtOptions>();

		var hubPath = PaymentStatusHub.HubPath;
		string? bearerHeaderToken = null;

		switch (authScenario)
		{
			case "malformed-query-token":
				hubPath = $"{PaymentStatusHub.HubPath}?access_token=not.a.valid.jwt";
				break;
			case "expired-query-token":
				var handler = new JwtSecurityTokenHandler();
				var creds = new SigningCredentials(
					new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwtOptions.SigningKey)),
					SecurityAlgorithms.HmacSha256);
				var expiredJwt = handler.WriteToken(new JwtSecurityToken(
					issuer: jwtOptions.Issuer,
					audience: jwtOptions.Audience,
					notBefore: DateTime.UtcNow.AddMinutes(-20),
					expires: DateTime.UtcNow.AddMinutes(-5),
					signingCredentials: creds));
				hubPath = $"{PaymentStatusHub.HubPath}?access_token={Uri.EscapeDataString(expiredJwt)}";
				break;
			case "valid-family-query-token":
				var familyJwt = tokenService.IssueToken(
					BillingDemoSeeder.DemoPayerId,
					"Jordan Rivera",
					"jordan.rivera@example.com",
					Roles.Family);
				hubPath = $"{PaymentStatusHub.HubPath}?access_token={Uri.EscapeDataString(familyJwt)}";
				break;
			case "valid-admin-bearer-header":
				bearerHeaderToken = tokenService.IssueToken(
					AdminUserId,
					"Ops Admin",
					"admin@example.com",
					Roles.Admin);
				break;
		}

		await using var connection = BuildHubConnection(hubPath, bearerHeaderToken);

		if (expectConnected)
		{
			await connection.StartAsync();
			connection.State.Should().Be(HubConnectionState.Connected, authScenario);
		}
		else
		{
			var startAction = async () => await connection.StartAsync();
			var ex = await startAction.Should().ThrowAsync<HttpRequestException>(authScenario);
			ex.Which.StatusCode.Should().Be(HttpStatusCode.Unauthorized, authScenario);
		}
	}

	[Theory]
	[InlineData("happy-succeeded", PaymentStatuses.Pending, InstallmentStatuses.Processing, "Succeeded", PaymentStatuses.Settled, InstallmentStatuses.Paid, 0, true)]
	[InlineData("happy-failed", PaymentStatuses.Pending, InstallmentStatuses.Processing, "Failed", PaymentStatuses.Failed, InstallmentStatuses.Failed, 0, true)]
	[InlineData("happy-replay-from-failed", PaymentStatuses.Failed, InstallmentStatuses.Failed, "Replay", PaymentStatuses.Pending, InstallmentStatuses.Processing, 1, true)]
	[InlineData("b6-out-of-order-failed-after-settled", PaymentStatuses.Settled, InstallmentStatuses.Paid, "Failed", PaymentStatuses.Settled, InstallmentStatuses.Paid, 0, false)]
	[InlineData("b5-replay-ignored-when-already-settled", PaymentStatuses.Settled, InstallmentStatuses.Paid, "Replay", PaymentStatuses.Settled, InstallmentStatuses.Paid, 0, false)]
	[InlineData("crash-recovery-settled-payment-heals-processing-installment", PaymentStatuses.Settled, InstallmentStatuses.Processing, "Succeeded", PaymentStatuses.Settled, InstallmentStatuses.Paid, 0, true)]
	[InlineData("duplicate-succeeded-idempotent", PaymentStatuses.Settled, InstallmentStatuses.Paid, "Succeeded", PaymentStatuses.Settled, InstallmentStatuses.Paid, 0, true)]
	public async Task PaymentOutcomeConsumers_StateTransitionAndRegressionMatrix_EnforcesTerminalInvariantsAndSignalRIsolation(
		string scenarioName,
		string initialPaymentStatus,
		string initialInstallmentStatus,
		string eventKind,
		string expectedPaymentStatus,
		string expectedInstallmentStatus,
		int expectedOutboxCount,
		bool expectSignalRPush)
	{
		var mongo = _factory!.Services.GetRequiredService<BillingMongoContext>();
		var bus = _factory.Services.GetRequiredService<IBus>();
		var nowUtc = DateTimeOffset.UtcNow;
		var paymentId = $"PAY-HUB-{Guid.NewGuid().ToString("N")[..6].ToUpperInvariant()}";

		// Seed payment + matching installment state directly in MongoDB.
		var payment = new PaymentRecord(
			Id: paymentId,
			EnrollmentId: BillingDemoSeeder.K12EnrollmentId,
			InstallmentNumber: 1,
			InstitutionId: BillingDemoSeeder.LincolnInstitutionId,
			PayerId: BillingDemoSeeder.DemoPayerId,
			AmountCents: 84_450,
			Currency: CurrencyCodes.Usd,
			PaymentMethodToken: BillingDemoSeeder.DefaultCardToken,
			PaymentMethodLast4: "4242",
			IdempotencyKey: $"hub-idem-{paymentId}",
			Status: initialPaymentStatus,
			TraceId: $"trace-{paymentId}",
			CreatedAtUtc: nowUtc.AddMinutes(-2),
			UpdatedAtUtc: nowUtc.AddMinutes(-1),
			GatewayTransactionId: initialPaymentStatus == PaymentStatuses.Settled ? GatewayTxId : null,
			ErrorCode: initialPaymentStatus == PaymentStatuses.Failed ? "GATEWAY_503" : null,
			ErrorMessage: initialPaymentStatus == PaymentStatuses.Failed ? "Prior outage" : null);

		await mongo.Payments.InsertOneAsync(payment);

		var installmentFilter = Builders<StudentEnrollment>.Filter.And(
			Builders<StudentEnrollment>.Filter.Eq(e => e.Id, BillingDemoSeeder.K12EnrollmentId),
			Builders<StudentEnrollment>.Filter.ElemMatch(e => e.Installments, i => i.InstallmentNumber == 1));

		await mongo.Enrollments.UpdateOneAsync(
			installmentFilter,
			Builders<StudentEnrollment>.Update
				.Set("Installments.$.Status", initialInstallmentStatus)
				.Set("Installments.$.PaymentId", paymentId)
				.Set("Installments.$.PaidAtUtc", initialInstallmentStatus == InstallmentStatuses.Paid ? nowUtc.AddMinutes(-1) : (DateTimeOffset?)null));

		// Connect 3 live SignalR clients: fam-001 (query string B0), fam-002 (must stay isolated!), and Admin (Bearer).
		var fam1Updates = new ConcurrentQueue<PaymentStatusUpdate>();
		var fam2Updates = new ConcurrentQueue<PaymentStatusUpdate>();
		var adminUpdates = new ConcurrentQueue<PaymentStatusUpdate>();

		await using var fam1Hub = await ConnectAuthenticatedHubAsync(BillingDemoSeeder.DemoPayerId, Roles.Family, useQueryToken: true, fam1Updates);
		await using var fam2Hub = await ConnectAuthenticatedHubAsync(SecondPayerId, Roles.Family, useQueryToken: true, fam2Updates);
		await using var adminHub = await ConnectAuthenticatedHubAsync(AdminUserId, Roles.Admin, useQueryToken: false, adminUpdates);

		// Publish the domain event onto the live MassTransit bus.
		switch (eventKind)
		{
			case "Succeeded":
				await bus.Publish(new PaymentSucceeded(
					PaymentId: paymentId,
					EnrollmentId: BillingDemoSeeder.K12EnrollmentId,
					InstallmentNumber: 1,
					InstitutionId: BillingDemoSeeder.LincolnInstitutionId,
					AmountCents: 84_450,
					Currency: CurrencyCodes.Usd,
					GatewayTransactionId: GatewayTxId,
					TraceId: payment.TraceId,
					ProcessedAtUtc: nowUtc));
				break;

			case "Failed":
				await bus.Publish(new PaymentFailed(
					PaymentId: paymentId,
					EnrollmentId: BillingDemoSeeder.K12EnrollmentId,
					InstallmentNumber: 1,
					InstitutionId: BillingDemoSeeder.LincolnInstitutionId,
					AmountCents: 84_450,
					Currency: CurrencyCodes.Usd,
					ErrorCode: "GATEWAY_503",
					ErrorMessage: "Late failure arrival",
					MovedToDlq: true,
					TraceId: payment.TraceId,
					FailedAtUtc: nowUtc));
				break;

			case "Replay":
				await bus.Publish(new PaymentReplayRequested(
					PaymentId: paymentId,
					ExceptionId: "EXC-HUB-001",
					RequestedBy: AdminUserId,
					ReasonCode: "GATEWAY_OUTAGE_RESOLVED",
					TraceId: $"trace-replay-{paymentId}",
					RequestedAtUtc: nowUtc));
				break;

			default:
				throw new ArgumentOutOfRangeException(nameof(eventKind), eventKind, null);
		}

		if (expectSignalRPush)
		{
			await Eventually.AssertAsync(
				() => Task.FromResult(!fam1Updates.IsEmpty && !adminUpdates.IsEmpty),
				because: $"scenario '{scenarioName}' must notify both fam-001 and Admin over SignalR");

			var fam1Event = fam1Updates.Single();
			var adminEvent = adminUpdates.Single();

			fam1Event.PaymentId.Should().Be(paymentId, scenarioName);
			fam1Event.Status.Should().Be(expectedPaymentStatus, scenarioName);
			adminEvent.PaymentId.Should().Be(paymentId, scenarioName);
			adminEvent.Status.Should().Be(expectedPaymentStatus, scenarioName);
		}
		else
		{
			// Allow consumer processing to finish and confirm zero bogus broadcasts were sent.
			await Task.Delay(NoEventQuietWindowMs);
			fam1Updates.Should().BeEmpty($"scenario '{scenarioName}' ({NoEventQuietWindowMsLabel}) must not broadcast to payer");
			adminUpdates.Should().BeEmpty($"scenario '{scenarioName}' ({NoEventQuietWindowMsLabel}) must not broadcast to admin");
		}

		// Strict multi-tenant isolation: fam-002 must NEVER receive fam-001's payment transitions!
		fam2Updates.Should().BeEmpty($"fam-002 must never receive SignalR updates for fam-001 in '{scenarioName}'");

		// Verify final MongoDB state matches invariants.
		var updatedPayment = await mongo.Payments.Find(p => p.Id == paymentId).SingleAsync();
		updatedPayment.Status.Should().Be(expectedPaymentStatus, scenarioName);

		var updatedEnrollment = await mongo.Enrollments.Find(e => e.Id == BillingDemoSeeder.K12EnrollmentId).SingleAsync();
		var updatedInstallment = updatedEnrollment.Installments.Single(i => i.InstallmentNumber == 1);
		updatedInstallment.Status.Should().Be(expectedInstallmentStatus, scenarioName);

		var outboxMessages = await mongo.OutboxMessages.Find(FilterDefinition<OutboxMessage>.Empty).ToListAsync();
		outboxMessages.Should().HaveCount(expectedOutboxCount, scenarioName);

		if (expectedOutboxCount == 1)
		{
			var replayPayload = JsonSerializer.Deserialize<PaymentRequested>(outboxMessages[0].PayloadJson, SerializerOptions);
			replayPayload.Should().NotBeNull();
			replayPayload!.PaymentId.Should().Be(paymentId);
			replayPayload.IsReplay.Should().BeTrue();
			updatedPayment.ErrorCode.Should().BeNull();
			updatedPayment.ErrorMessage.Should().BeNull();
		}

		if (expectedPaymentStatus == PaymentStatuses.Settled)
		{
			updatedPayment.GatewayTransactionId.Should().Be(GatewayTxId, scenarioName);
			updatedInstallment.PaidAtUtc.Should().NotBeNull(scenarioName);
			await LedgerConservationAsserter.AssertConservedAsync(mongo, requireNoInFlightProcessing: true);
		}
	}

	[Theory]
	[InlineData("PAY-DOES-NOT-EXIST")]
	[InlineData("PAY-UNKNOWN-999")]
	public async Task PaymentReplayRequestedConsumer_UnknownPaymentId_NoOpsCleanlyWithoutOutboxOrBroadcast(
		string missingPaymentId)
	{
		var mongo = _factory!.Services.GetRequiredService<BillingMongoContext>();
		var bus = _factory.Services.GetRequiredService<IBus>();
		var adminUpdates = new ConcurrentQueue<PaymentStatusUpdate>();
		await using var adminHub = await ConnectAuthenticatedHubAsync(AdminUserId, Roles.Admin, useQueryToken: false, adminUpdates);

		await bus.Publish(new PaymentReplayRequested(
			PaymentId: missingPaymentId,
			ExceptionId: "EXC-MISSING",
			RequestedBy: AdminUserId,
			ReasonCode: "MANUAL_CHECK",
			TraceId: "trace-missing",
			RequestedAtUtc: DateTimeOffset.UtcNow));

		await Task.Delay(NoEventQuietWindowMs);

		(await mongo.OutboxMessages.CountDocumentsAsync(FilterDefinition<OutboxMessage>.Empty)).Should().Be(0);
		adminUpdates.Should().BeEmpty();
	}

	private async Task<HubConnection> ConnectAuthenticatedHubAsync(
		string userId,
		string role,
		bool useQueryToken,
		ConcurrentQueue<PaymentStatusUpdate> sink)
	{
		var tokenService = _factory!.Services.GetRequiredService<JwtTokenService>();
		var jwt = tokenService.IssueToken(userId, $"Test {userId}", $"{userId}@example.com", role);

		var hubPath = useQueryToken
			? $"{PaymentStatusHub.HubPath}?access_token={Uri.EscapeDataString(jwt)}"
			: PaymentStatusHub.HubPath;

		var connection = BuildHubConnection(hubPath, useQueryToken ? null : jwt);
		connection.On<PaymentStatusUpdate>(nameof(IPaymentStatusClient.PaymentStatusChanged), update => sink.Enqueue(update));
		await connection.StartAsync();
		return connection;
	}

	private HubConnection BuildHubConnection(string relativeHubPath, string? bearerToken)
	{
		var hubUri = new Uri(_factory!.Server.BaseAddress, relativeHubPath);
		return new HubConnectionBuilder()
			.WithUrl(hubUri, options =>
			{
				options.HttpMessageHandlerFactory = _ => _factory.Server.CreateHandler();
				options.Transports = HttpTransportType.LongPolling;
				if (!string.IsNullOrWhiteSpace(bearerToken))
				{
					options.AccessTokenProvider = () => Task.FromResult<string?>(bearerToken);
				}
			})
			.Build();
	}
}
