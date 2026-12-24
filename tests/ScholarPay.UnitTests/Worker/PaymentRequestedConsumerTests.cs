using System.Net;
using FluentAssertions;
using MassTransit;
using MassTransit.Testing;
using Microsoft.Extensions.DependencyInjection;
using ScholarPay.Payments.Worker.Consumers;
using ScholarPay.Payments.Worker.Services;
using ScholarPay.Shared.Contracts;
using ScholarPay.Shared.Observability;
using Xunit;

namespace ScholarPay.UnitTests.Worker;

public sealed class PaymentRequestedConsumerTests
{
	private const long SampleAmountCents = 84_450;

	[Fact]
	public async Task Consume_GatewayAuthorizes_PublishesPaymentSucceededWithGatewayTransactionId()
	{
		var fakeGateway = new StubGatewayClient(request => Task.FromResult(new GatewayChargeResponse(
			GatewayTransactionId: "GW-UNIT001",
			PaymentId: request.PaymentId,
			AuthorizedAmountCents: request.AmountCents,
			Status: "Authorized",
			AuthorizedAtUtc: DateTimeOffset.UtcNow)));

		await using var provider = BuildServiceProvider(fakeGateway);
		var harness = provider.GetRequiredService<ITestHarness>();
		await harness.Start();

		var evt = MakePaymentRequested("PAY-UNIT001");
		await harness.Bus.Publish(evt);

		(await harness.Consumed.Any<PaymentRequested>()).Should().BeTrue();
		(await harness.Published.Any<PaymentSucceeded>()).Should().BeTrue();

		var published = harness.Published.Select<PaymentSucceeded>().Single().Context.Message;
		published.PaymentId.Should().Be("PAY-UNIT001");
		published.GatewayTransactionId.Should().Be("GW-UNIT001");
		published.AmountCents.Should().Be(SampleAmountCents);
	}

	[Fact]
	public async Task Consume_GatewayReturns503_FaultConsumerPublishesPaymentFailedWithMovedToDlq()
	{
		var fakeGateway = new StubGatewayClient(_ =>
			throw new GatewayChargeException(
				HttpStatusCode.ServiceUnavailable,
				"GATEWAY_503",
				"Gateway returned HTTP 503 for payment PAY-UNIT503"));

		await using var provider = BuildServiceProvider(fakeGateway);
		var harness = provider.GetRequiredService<ITestHarness>();
		await harness.Start();

		var evt = MakePaymentRequested("PAY-UNIT503");
		await harness.Bus.Publish(evt);

		(await harness.Published.Any<Fault<PaymentRequested>>()).Should().BeTrue();
		(await harness.Published.Any<PaymentFailed>()).Should().BeTrue();

		var failed = harness.Published.Select<PaymentFailed>().Single().Context.Message;
		failed.PaymentId.Should().Be("PAY-UNIT503");
		failed.ErrorCode.Should().Be("GATEWAY_503");
		failed.MovedToDlq.Should().BeTrue();
	}

	private static ServiceProvider BuildServiceProvider(IGatewayClient gatewayClient)
	{
		var services = new ServiceCollection();
		services.AddLogging();
		services.AddMetrics();
		services.AddSingleton<ScholarPayMetrics>();
		services.AddSingleton(gatewayClient);
		services.AddMassTransitTestHarness(cfg =>
		{
			cfg.AddConsumer<PaymentRequestedConsumer>();
			cfg.AddConsumer<PaymentRequestedFaultConsumer>();
		});

		return services.BuildServiceProvider(true);
	}

	private static PaymentRequested MakePaymentRequested(string paymentId) =>
		new(
			PaymentId: paymentId,
			EnrollmentId: "ENR-001",
			InstallmentNumber: 1,
			InstitutionId: "INST-K12-LINCOLN",
			PayerId: "fam-001",
			AmountCents: SampleAmountCents,
			Currency: CurrencyCodes.Usd,
			PaymentMethodToken: "tok_card_demo4242",
			PaymentMethodLast4: "4242",
			IdempotencyKey: $"idem-{paymentId}",
			TraceId: "trace-unit-001",
			RequestedAtUtc: DateTimeOffset.UtcNow);

	private sealed class StubGatewayClient(
		Func<GatewayChargeRequest, Task<GatewayChargeResponse>> handler) : IGatewayClient
	{
		public Task<GatewayChargeResponse> AuthorizeChargeAsync(
			GatewayChargeRequest request,
			CancellationToken cancellationToken = default) =>
			handler(request);
	}
}
