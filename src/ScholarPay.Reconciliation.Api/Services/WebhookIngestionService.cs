using MassTransit;
using Microsoft.Extensions.Logging;
using MongoDB.Driver;
using ScholarPay.Reconciliation.Api.Domain;
using ScholarPay.Reconciliation.Api.Infrastructure;
using ScholarPay.Shared.Contracts;
using ScholarPay.Shared.Security;

namespace ScholarPay.Reconciliation.Api.Services;

public sealed class WebhookVerificationOptions
{
	public const string SectionName = "Webhook";
	public const string DefaultSecret = "ScholarPay-Dev-WebhookSecret-ReplaceInProduction-2026!";

	public string Secret { get; init; } = DefaultSecret;
}

public enum WebhookIngestionStatus
{
	Accepted,
	Duplicate,
	InvalidSignature,
	InvalidPayload,
}

public sealed record WebhookIngestionResult(
	WebhookIngestionStatus Status,
	GatewaySettlementRecord? Record = null,
	string? ErrorMessage = null);

public sealed class WebhookIngestionService(
	ReconciliationMongoContext mongoContext,
	IPublishEndpoint publishEndpoint,
	WebhookVerificationOptions options,
	ILogger<WebhookIngestionService> logger)
{
	private const int DuplicateKeyMongoErrorCode = 11000;

	public async Task<WebhookIngestionResult> IngestSettlementWebhookAsync(
		string rawBody,
		string? signatureHeader,
		CancellationToken cancellationToken = default)
	{
		if (!WebhookSigner.VerifySignature(rawBody, signatureHeader, options.Secret))
		{
			WebhookIngestionLog.InvalidWebhookSignature(logger);
			return new WebhookIngestionResult(
				WebhookIngestionStatus.InvalidSignature,
				ErrorMessage: $"Missing or invalid {HeaderNames.WebhookSignature} HMAC-SHA256 signature.");
		}

		var validation = WebhookPayloadValidator.TryParseAndValidate(rawBody, out var payload);
		if (!validation.IsValid || payload is null)
		{
			WebhookIngestionLog.InvalidWebhookPayload(logger, validation.ErrorMessage ?? "Validation failed.");
			return new WebhookIngestionResult(
				WebhookIngestionStatus.InvalidPayload,
				ErrorMessage: validation.ErrorMessage);
		}

		var record = new GatewaySettlementRecord(
			WebhookId: payload.WebhookId.Trim(),
			GatewayTransactionId: payload.GatewayTransactionId.Trim(),
			PaymentId: payload.PaymentId.Trim(),
			InstitutionId: payload.InstitutionId.Trim(),
			SettledAmountCents: payload.SettledAmountCents,
			Currency: payload.Currency.Trim().ToUpperInvariant(),
			Status: payload.Status.Trim(),
			SettledAtUtc: payload.SettledAtUtc,
			ReceivedAtUtc: DateTimeOffset.UtcNow,
			ProcessorNotes: payload.ProcessorNotes,
			RawPayloadJson: rawBody);

		try
		{
			await mongoContext.GatewaySettlements.InsertOneAsync(record, cancellationToken: cancellationToken);
		}
		catch (MongoWriteException ex) when (ex.WriteError?.Code == DuplicateKeyMongoErrorCode)
		{
			var existing = await mongoContext.GatewaySettlements
				.Find(s => s.WebhookId == record.WebhookId)
				.FirstOrDefaultAsync(cancellationToken) ?? record;

			WebhookIngestionLog.DuplicateWebhookIgnored(logger, existing.WebhookId, existing.PaymentId);
			return new WebhookIngestionResult(WebhookIngestionStatus.Duplicate, existing);
		}

		await publishEndpoint.Publish(
			new SettlementReceived(
				WebhookId: record.WebhookId,
				GatewayTransactionId: record.GatewayTransactionId,
				PaymentId: record.PaymentId,
				InstitutionId: record.InstitutionId,
				SettledAmountCents: record.SettledAmountCents,
				Currency: record.Currency,
				Status: record.Status,
				SettledAtUtc: record.SettledAtUtc),
			cancellationToken);

		WebhookIngestionLog.SettlementWebhookIngested(
			logger,
			record.WebhookId,
			record.PaymentId,
			record.GatewayTransactionId,
			record.SettledAmountCents);

		return new WebhookIngestionResult(WebhookIngestionStatus.Accepted, record);
	}
}

internal static partial class WebhookIngestionLog
{
	[LoggerMessage(
		Level = LogLevel.Warning,
		Message = "Rejected incoming settlement webhook due to missing or invalid HMAC signature.")]
	public static partial void InvalidWebhookSignature(ILogger logger);

	[LoggerMessage(
		Level = LogLevel.Warning,
		Message = "Rejected signed settlement webhook due to invalid payload: {ErrorMessage}")]
	public static partial void InvalidWebhookPayload(ILogger logger, string errorMessage);

	[LoggerMessage(
		Level = LogLevel.Information,
		Message = "Ignored duplicate settlement webhook {WebhookId} for payment {PaymentId}.")]
	public static partial void DuplicateWebhookIgnored(ILogger logger, string webhookId, string paymentId);

	[LoggerMessage(
		Level = LogLevel.Information,
		Message = "Ingested settlement webhook {WebhookId} for payment {PaymentId} (gateway tx {GatewayTransactionId}, {SettledAmountCents} cents).")]
	public static partial void SettlementWebhookIngested(
		ILogger logger,
		string webhookId,
		string paymentId,
		string gatewayTransactionId,
		long settledAmountCents);
}
