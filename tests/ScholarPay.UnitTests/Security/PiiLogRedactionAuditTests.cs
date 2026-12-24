using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using ScholarPay.Billing.Api.Controllers;
using ScholarPay.Billing.Api.Infrastructure;
using ScholarPay.Billing.Api.Models;
using ScholarPay.Gateway.Mock.Services;
using ScholarPay.Shared.Chaos;
using ScholarPay.Shared.Contracts;
using ScholarPay.Shared.Security;
using Serilog;
using Serilog.Core;
using Serilog.Events;
using Serilog.Extensions.Logging;
using Xunit;

namespace ScholarPay.UnitTests.Security;

[Trait("Category", "Security")]
public sealed class PiiLogRedactionAuditTests
{
	private const string TestSigningKey = "AuditTest-SigningKey-MustBeAtLeast32BytesLong-2026!";

	[Theory]
	[InlineData(Roles.Family, BillingDemoSeeder.DemoPayerEmail, "j***@example.com", true)]
	[InlineData(Roles.Admin, "alex.chen@scholarpay.edu", "a***@scholarpay.edu", true)]
	[InlineData("SuperUser", "super@example.com", "", false)]
	[InlineData("", "blank@example.com", "", false)]
	public void AuthController_IssueDemoToken_LogsOnlyMaskedEmailAndNeverRawEmailOrJwt(
		string role,
		string rawEmail,
		string expectedMaskedEmail,
		bool expectSuccess)
	{
		var sink = new CapturingLogSink();
		using var loggerFactory = CreateSerilogFactory(sink);
		var tokenService = new JwtTokenService(new JwtOptions { SigningKey = TestSigningKey });
		var controller = new AuthController(tokenService, loggerFactory.CreateLogger<AuthController>());

		var result = controller.IssueDemoToken(new DemoTokenRequest(role));

		if (expectSuccess)
		{
			var ok = result.Result.Should().BeOfType<OkObjectResult>().Subject;
			var payload = ok.Value.Should().BeOfType<DemoTokenResponse>().Subject;

			sink.Events.Should().NotBeEmpty();
			sink.AllRenderedText().Should().Contain(expectedMaskedEmail);
			sink.AssertNeverContains(rawEmail);
			sink.AssertNeverContains(payload.Token);
		}
		else
		{
			result.Result.Should().BeOfType<BadRequestObjectResult>();
			sink.AssertNeverContains(rawEmail);
		}
	}

	[Theory]
	// Happy path: normal charge
	[InlineData("tok_card_demo4242", 0, false, GatewayChargeOutcomeStatus.Authorized)]
	// Non-happy: 100% Chaos 503 outage
	[InlineData("tok_ach_demo9911", 100, false, GatewayChargeOutcomeStatus.SimulatedOutage)]
	// Edge: dropped settlement webhook
	[InlineData("tok_card_secret9876", 0, true, GatewayChargeOutcomeStatus.Authorized)]
	// Non-happy: raw 16-digit PANs must be rejected and never logged
	[InlineData("4111111111111111", 0, false, GatewayChargeOutcomeStatus.ValidationFailed)]
	[InlineData("4111-1111-1111-4242", 0, false, GatewayChargeOutcomeStatus.ValidationFailed)]
	public async Task GatewayProcessorService_ProcessCharge_NeverLeaksRawPaymentTokenOrRawPanIntoLogs(
		string submittedTokenOrPan,
		int failureRatePercent,
		bool dropSettlementWebhook,
		GatewayChargeOutcomeStatus expectedOutcome)
	{
		var sink = new CapturingLogSink();
		using var loggerFactory = CreateSerilogFactory(sink);

		var chaosStore = new ChaosConfigStore(loggerFactory.CreateLogger<ChaosConfigStore>());
		chaosStore.Update(new ChaosSettings
		{
			GatewayFailureRatePercent = failureRatePercent,
			DropSettlementWebhook = dropSettlementWebhook,
		});

		var webhookOptions = new GatewayWebhookOptions
		{
			ReconciliationWebhookUrl = "http://localhost:5999/api/webhooks/settlement",
			Secret = "audit-webhook-secret",
			DeliveryDelayMs = 0,
		};

		using var stubFactory = new StubHttpClientFactory();
		var processor = new GatewayProcessorService(
			chaosStore,
			stubFactory,
			webhookOptions,
			loggerFactory.CreateLogger<GatewayProcessorService>());

		var request = new GatewayChargeRequest(
			PaymentId: "PAY-AUDIT01",
			EnrollmentId: "ENR-001",
			InstallmentNumber: 1,
			InstitutionId: "INST-K12-LINCOLN",
			AmountCents: 84_450,
			Currency: CurrencyCodes.Usd,
			PaymentMethodToken: submittedTokenOrPan,
			IdempotencyKey: "idem-audit-01");

		var outcome = await processor.ProcessChargeAsync(request);

		outcome.Status.Should().Be(expectedOutcome);
		sink.AssertNeverContains(submittedTokenOrPan);
		sink.AssertNeverContains("4111111111111111");
		sink.AssertNeverContains("4111-1111-1111-4242");
		sink.AssertNeverContains(webhookOptions.Secret);
	}

	[Theory]
	[InlineData("tok_card_demo4242", "tok_****4242")]
	[InlineData("tok_ach_demo9911", "tok_****9911")]
	[InlineData("4111111111111111", "[redacted]")]
	[InlineData("4111-1111-1111-4242", "[redacted]")]
	public void StructuredLoggingPipeline_WithPiiRedactor_EmitsMaskedTokenAndNeverRawSensitiveValue(
		string rawInput,
		string expectedMaskedValue)
	{
		var sink = new CapturingLogSink();
		using var loggerFactory = CreateSerilogFactory(sink);
		var logger = loggerFactory.CreateLogger("ScholarPay.Audit.Test");

		var masked = PiiRedactor.MaskToken(rawInput);
		PiiAuditTestLog.QueuedPayment(logger, "PAY-AUDIT02", masked);

		sink.AllRenderedText().Should().Contain(expectedMaskedValue);
		sink.AssertNeverContains(rawInput);
	}

	private static SerilogLoggerFactory CreateSerilogFactory(CapturingLogSink sink)
	{
		var serilogLogger = new LoggerConfiguration()
			.MinimumLevel.Debug()
			.WriteTo.Sink(sink)
			.CreateLogger();

		return new SerilogLoggerFactory(serilogLogger, dispose: true);
	}

	private sealed class CapturingLogSink : ILogEventSink
	{
		public ConcurrentQueue<LogEvent> Events { get; } = new();

		public void Emit(LogEvent logEvent) => Events.Enqueue(logEvent);

		public string AllRenderedText() =>
			string.Join(
				Environment.NewLine,
				Events.Select(e =>
					$"{e.RenderMessage(CultureInfo.InvariantCulture)} | {string.Join(", ", e.Properties.Select(p => $"{p.Key}={p.Value}"))}"));

		public void AssertNeverContains(string sensitiveValue)
		{
			if (string.IsNullOrEmpty(sensitiveValue))
			{
				return;
			}

			AllRenderedText().Should().NotContain(
				sensitiveValue,
				$"sensitive value '{sensitiveValue}' must never leak into structured logs");
		}
	}

	private sealed class StubHttpClientFactory : IHttpClientFactory, IDisposable
	{
		private readonly HttpMessageHandler _handler = new OkHttpHandler();
		private readonly HttpClient _client;

		public StubHttpClientFactory()
		{
			_client = new HttpClient(_handler);
		}

		public HttpClient CreateClient(string name) => _client;

		public void Dispose()
		{
			_client.Dispose();
			_handler.Dispose();
		}

		private sealed class OkHttpHandler : HttpMessageHandler
		{
			protected override Task<HttpResponseMessage> SendAsync(
				HttpRequestMessage request,
				CancellationToken cancellationToken) =>
				Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
		}
	}
}

internal static partial class PiiAuditTestLog
{
	[LoggerMessage(
		Level = LogLevel.Information,
		Message = "Queued payment {PaymentId} with token {MaskedToken}")]
	public static partial void QueuedPayment(
		Microsoft.Extensions.Logging.ILogger logger,
		string paymentId,
		string maskedToken);
}
