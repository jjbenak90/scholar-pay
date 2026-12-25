using System.Text.Json;
using System.Text.RegularExpressions;
using ScholarPay.Shared.Contracts;

namespace ScholarPay.Reconciliation.Api.Domain;

public static partial class WebhookPayloadValidator
{
	private static readonly JsonSerializerOptions SerializerOptions = new(JsonSerializerDefaults.Web);

	public static ValidationOutcome TryParseAndValidate(
		string? rawBody,
		out GatewaySettlementWebhook? payload)
	{
		payload = null;

		if (string.IsNullOrWhiteSpace(rawBody))
		{
			return ValidationOutcome.Invalid("Webhook request body must not be empty.");
		}

		if (RawPanRegex().IsMatch(rawBody))
		{
			return ValidationOutcome.Invalid("Webhook payload must not contain raw payment card numbers.");
		}

		GatewaySettlementWebhook? parsed;
		try
		{
			parsed = JsonSerializer.Deserialize<GatewaySettlementWebhook>(rawBody, SerializerOptions);
		}
		catch (JsonException)
		{
			return ValidationOutcome.Invalid("Webhook payload is not valid JSON.");
		}

		if (parsed is null)
		{
			return ValidationOutcome.Invalid("Webhook payload could not be parsed.");
		}

		if (string.IsNullOrWhiteSpace(parsed.WebhookId))
		{
			return ValidationOutcome.Invalid("WebhookId is required.");
		}

		if (string.IsNullOrWhiteSpace(parsed.GatewayTransactionId))
		{
			return ValidationOutcome.Invalid("GatewayTransactionId is required.");
		}

		if (string.IsNullOrWhiteSpace(parsed.PaymentId))
		{
			return ValidationOutcome.Invalid("PaymentId is required.");
		}

		if (string.IsNullOrWhiteSpace(parsed.InstitutionId))
		{
			return ValidationOutcome.Invalid("InstitutionId is required.");
		}

		if (parsed.SettledAmountCents <= 0)
		{
			return ValidationOutcome.Invalid("SettledAmountCents must be a positive integer amount in cents.");
		}

		if (string.IsNullOrWhiteSpace(parsed.Currency))
		{
			return ValidationOutcome.Invalid("Currency is required.");
		}

		if (string.IsNullOrWhiteSpace(parsed.Status))
		{
			return ValidationOutcome.Invalid("Status is required.");
		}

		payload = parsed;
		return ValidationOutcome.Valid;
	}

	[GeneratedRegex(@"(?<!\d)(?:4\d{3}|5[1-5]\d{2}|6011)[ -]?\d{4}[ -]?\d{4}[ -]?\d{4}(?!\d)", RegexOptions.CultureInvariant)]
	private static partial Regex RawPanRegex();
}
