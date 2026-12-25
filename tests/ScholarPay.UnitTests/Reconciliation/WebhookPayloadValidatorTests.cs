using System.Text.Json;
using FluentAssertions;
using ScholarPay.Reconciliation.Api.Domain;
using ScholarPay.Shared.Contracts;
using Xunit;

namespace ScholarPay.UnitTests.Reconciliation;

[Trait("Category", "Unit")]
[Trait("Category", "Security")]
[Trait("Category", "Reconciliation")]
public sealed class WebhookPayloadValidatorTests
{
	private static readonly JsonSerializerOptions SerializerOptions = new(JsonSerializerDefaults.Web);
	private static readonly DateTimeOffset FixedUtc = new(2026, 12, 25, 16, 45, 0, TimeSpan.Zero);

	[Theory]
	[InlineData(84_450L, null)]
	[InlineData(1L, "Smallest positive cent settlement")]
	[InlineData(98_765_432L, "Chaos-injected duplicate settlement")]
	public void TryParseAndValidate_ValidSignedPayloads_ReturnsValidWithParsedContract(
		long amountCents,
		string? processorNotes)
	{
		var rawJson = JsonSerializer.Serialize(
			new GatewaySettlementWebhook(
				WebhookId: "WHK-VALID-1",
				GatewayTransactionId: "GW-VALID-1",
				PaymentId: "PAY-VALID-1",
				InstitutionId: "INST-K12-LINCOLN",
				SettledAmountCents: amountCents,
				Currency: CurrencyCodes.Usd,
				Status: "Settled",
				SettledAtUtc: FixedUtc,
				ProcessorNotes: processorNotes),
			SerializerOptions);

		var outcome = WebhookPayloadValidator.TryParseAndValidate(rawJson, out var parsed);

		outcome.IsValid.Should().BeTrue();
		outcome.ErrorMessage.Should().BeNull();
		parsed.Should().NotBeNull();
		parsed!.SettledAmountCents.Should().Be(amountCents);
		parsed.WebhookId.Should().Be("WHK-VALID-1");
	}

	[Theory]
	[InlineData(null, "empty")]
	[InlineData("", "empty")]
	[InlineData("   ", "empty")]
	[InlineData("null", "parsed")]
	[InlineData("{not-json", "valid JSON")]
	[InlineData("""{"webhookId":"","gatewayTransactionId":"GW-1","paymentId":"PAY-1","institutionId":"INST-1","settledAmountCents":100,"currency":"USD","status":"Settled","settledAtUtc":"2026-12-25T16:45:00Z"}""", "WebhookId")]
	[InlineData("""{"webhookId":"WHK-1","gatewayTransactionId":"","paymentId":"PAY-1","institutionId":"INST-1","settledAmountCents":100,"currency":"USD","status":"Settled","settledAtUtc":"2026-12-25T16:45:00Z"}""", "GatewayTransactionId")]
	[InlineData("""{"webhookId":"WHK-1","gatewayTransactionId":"GW-1","paymentId":"","institutionId":"INST-1","settledAmountCents":100,"currency":"USD","status":"Settled","settledAtUtc":"2026-12-25T16:45:00Z"}""", "PaymentId")]
	[InlineData("""{"webhookId":"WHK-1","gatewayTransactionId":"GW-1","paymentId":"PAY-1","institutionId":"","settledAmountCents":100,"currency":"USD","status":"Settled","settledAtUtc":"2026-12-25T16:45:00Z"}""", "InstitutionId")]
	[InlineData("""{"webhookId":"WHK-1","gatewayTransactionId":"GW-1","paymentId":"PAY-1","institutionId":"INST-1","settledAmountCents":0,"currency":"USD","status":"Settled","settledAtUtc":"2026-12-25T16:45:00Z"}""", "SettledAmountCents")]
	[InlineData("""{"webhookId":"WHK-1","gatewayTransactionId":"GW-1","paymentId":"PAY-1","institutionId":"INST-1","settledAmountCents":-250,"currency":"USD","status":"Settled","settledAtUtc":"2026-12-25T16:45:00Z"}""", "SettledAmountCents")]
	[InlineData("""{"webhookId":"WHK-1","gatewayTransactionId":"GW-1","paymentId":"PAY-1","institutionId":"INST-1","settledAmountCents":100,"currency":"","status":"Settled","settledAtUtc":"2026-12-25T16:45:00Z"}""", "Currency")]
	[InlineData("""{"webhookId":"WHK-1","gatewayTransactionId":"GW-1","paymentId":"PAY-1","institutionId":"INST-1","settledAmountCents":100,"currency":"USD","status":"","settledAtUtc":"2026-12-25T16:45:00Z"}""", "Status")]
	public void TryParseAndValidate_InvalidOrMalformedPayloads_ReturnsInvalidWithDescriptiveReason(
		string? rawJson,
		string expectedErrorFragment)
	{
		var outcome = WebhookPayloadValidator.TryParseAndValidate(rawJson, out var parsed);

		outcome.IsValid.Should().BeFalse();
		outcome.ErrorMessage.Should().Contain(expectedErrorFragment);
		parsed.Should().BeNull();
	}

	[Theory]
	[InlineData("4111111111111111")]
	[InlineData("4111-1111-1111-4242")]
	[InlineData("5500 0000 0000 0004")]
	[InlineData("6011000990139424")]
	public void TryParseAndValidate_RawCardPanEmbeddedInWebhook_IsRejectedForPciHygiene(string rawPan)
	{
		var rawJson = JsonSerializer.Serialize(
			new GatewaySettlementWebhook(
				WebhookId: "WHK-PAN-1",
				GatewayTransactionId: "GW-PAN-1",
				PaymentId: "PAY-PAN-1",
				InstitutionId: "INST-K12-LINCOLN",
				SettledAmountCents: 84_450,
				Currency: CurrencyCodes.Usd,
				Status: "Settled",
				SettledAtUtc: FixedUtc,
				ProcessorNotes: $"Accidental card leak {rawPan}"),
			SerializerOptions);

		var outcome = WebhookPayloadValidator.TryParseAndValidate(rawJson, out var parsed);

		outcome.IsValid.Should().BeFalse();
		outcome.ErrorMessage.Should().Contain("card numbers");
		parsed.Should().BeNull();
	}
}
