using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using ScholarPay.Gateway.Mock.Domain;
using ScholarPay.Shared.Contracts;
using ScholarPay.Shared.Security;

namespace ScholarPay.Gateway.Mock.Services;

public sealed class GatewayWebhookOptions
{
	public const string SectionName = "Webhook";
	public const int DefaultDeliveryDelayMs = 250;

	public string ReconciliationWebhookUrl { get; init; } = "http://localhost:5002/api/webhooks/settlement";
	public string Secret { get; init; } = "ScholarPay-Dev-WebhookSecret-ReplaceInProduction-2026!";
	public int DeliveryDelayMs { get; init; } = DefaultDeliveryDelayMs;
}

public enum GatewayChargeOutcomeStatus
{
	Authorized,
	ValidationFailed,
	SimulatedOutage,
}

public sealed record GatewayChargeResult(
	GatewayChargeOutcomeStatus Status,
	GatewayChargeResponse? Response = null,
	string? ErrorMessage = null);

public sealed class GatewayProcessorService(
	ChaosConfigStore chaosStore,
	IHttpClientFactory httpClientFactory,
	GatewayWebhookOptions webhookOptions,
	ILogger<GatewayProcessorService> logger) : IAsyncDisposable
{
	public const string WebhookClientName = "ReconciliationWebhook";
	private const string AuthorizedStatus = "Authorized";
	private const string SettledStatus = "Settled";
	private const int ShortIdLength = 8;
	private static readonly TimeSpan ShutdownDrainTimeout = TimeSpan.FromSeconds(5);

	private static readonly JsonSerializerOptions SerializerOptions = new(JsonSerializerDefaults.Web);
	private readonly ConcurrentDictionary<long, Task> _pendingWebhookTasks = new();
	private long _nextWebhookTaskId;

	public async Task<GatewayChargeResult> ProcessChargeAsync(
		GatewayChargeRequest request,
		CancellationToken cancellationToken = default)
	{
		if (request is null || string.IsNullOrWhiteSpace(request.PaymentId) || request.AmountCents <= 0)
		{
			return new GatewayChargeResult(
				GatewayChargeOutcomeStatus.ValidationFailed,
				ErrorMessage: "PaymentId and positive AmountCents are required.");
		}

		if (!PiiRedactor.IsSafePaymentToken(request.PaymentMethodToken))
		{
			return new GatewayChargeResult(
				GatewayChargeOutcomeStatus.ValidationFailed,
				ErrorMessage: "Only tokenized payment references (tok_card_* or tok_ach_*) are accepted.");
		}

		var settings = chaosStore.GetCurrent();
		var roll = Random.Shared.Next(
			GatewaySimulationPlanner.MinRollInclusive,
			GatewaySimulationPlanner.MaxRollExclusive);
		var plan = GatewaySimulationPlanner.CreatePlan(request.AmountCents, settings, roll);

		if (plan.DelayMs > 0)
		{
			await Task.Delay(plan.DelayMs, cancellationToken);
		}

		if (plan.ShouldFailWith503)
		{
			GatewayProcessorLog.SimulatedGatewayOutage(logger, request.PaymentId, settings.GatewayFailureRatePercent);
			return new GatewayChargeResult(
				GatewayChargeOutcomeStatus.SimulatedOutage,
				ErrorMessage: "Simulated gateway 503 outage triggered by Chaos settings.");
		}

		var nowUtc = DateTimeOffset.UtcNow;
		var transactionId = $"{IdPrefixes.GatewayTransaction}{Guid.NewGuid().ToString("N")[..ShortIdLength].ToUpperInvariant()}";
		var response = new GatewayChargeResponse(
			GatewayTransactionId: transactionId,
			PaymentId: request.PaymentId,
			AuthorizedAmountCents: request.AmountCents,
			Status: AuthorizedStatus,
			AuthorizedAtUtc: nowUtc);

		GatewayProcessorLog.ChargeAuthorized(logger, request.PaymentId, transactionId, request.AmountCents);

		if (plan.EmitSettlementWebhook)
		{
			TrackWebhookDelivery(request, transactionId, plan);
		}
		else
		{
			GatewayProcessorLog.SettlementWebhookDroppedByChaos(logger, request.PaymentId, transactionId);
		}

		return new GatewayChargeResult(GatewayChargeOutcomeStatus.Authorized, response);
	}

	public async Task WaitForPendingWebhooksAsync(CancellationToken cancellationToken = default)
	{
		var snapshot = _pendingWebhookTasks.Values.ToArray();
		if (snapshot.Length == 0)
		{
			return;
		}

		await Task.WhenAll(snapshot).WaitAsync(cancellationToken);
	}

	public async ValueTask DisposeAsync()
	{
		using var cts = new CancellationTokenSource(ShutdownDrainTimeout);
		try
		{
			await WaitForPendingWebhooksAsync(cts.Token);
		}
		catch (OperationCanceledException)
		{
			// Best-effort drain during host shutdown.
		}
	}

	private void TrackWebhookDelivery(
		GatewayChargeRequest request,
		string primaryTransactionId,
		GatewaySimulationPlan plan)
	{
		var taskId = Interlocked.Increment(ref _nextWebhookTaskId);
		var deliveryTask = EmitSettlementWebhooksTrackedAsync(taskId, request, primaryTransactionId, plan);
		_pendingWebhookTasks[taskId] = deliveryTask;
	}

	private async Task EmitSettlementWebhooksTrackedAsync(
		long taskId,
		GatewayChargeRequest request,
		string primaryTransactionId,
		GatewaySimulationPlan plan)
	{
		try
		{
			await EmitSettlementWebhooksInBackgroundAsync(request, primaryTransactionId, plan);
		}
		finally
		{
			_pendingWebhookTasks.TryRemove(taskId, out _);
		}
	}

	private async Task EmitSettlementWebhooksInBackgroundAsync(
		GatewayChargeRequest request,
		string primaryTransactionId,
		GatewaySimulationPlan plan)
	{
		try
		{
			if (webhookOptions.DeliveryDelayMs > 0)
			{
				await Task.Delay(webhookOptions.DeliveryDelayMs);
			}

			var client = httpClientFactory.CreateClient(WebhookClientName);

			for (var attempt = 0; attempt < plan.SettlementWebhookCount; attempt++)
			{
				var webhookId = $"{IdPrefixes.Webhook}{Guid.NewGuid().ToString("N")[..ShortIdLength].ToUpperInvariant()}";
				var gatewayTxId = attempt == 0
					? primaryTransactionId
					: $"{IdPrefixes.GatewayTransaction}{Guid.NewGuid().ToString("N")[..ShortIdLength].ToUpperInvariant()}";
				var notes = attempt == 0 ? null : "Chaos-injected duplicate settlement";

				var webhookPayload = new GatewaySettlementWebhook(
					WebhookId: webhookId,
					GatewayTransactionId: gatewayTxId,
					PaymentId: request.PaymentId,
					InstitutionId: request.InstitutionId,
					SettledAmountCents: plan.SettledAmountCents,
					Currency: request.Currency,
					Status: SettledStatus,
					SettledAtUtc: DateTimeOffset.UtcNow,
					ProcessorNotes: notes);

				var rawJson = JsonSerializer.Serialize(webhookPayload, SerializerOptions);
				var signature = WebhookSigner.ComputeSignature(rawJson, webhookOptions.Secret);

				using var httpRequest = new HttpRequestMessage(
					HttpMethod.Post,
					new Uri(webhookOptions.ReconciliationWebhookUrl, UriKind.Absolute))
				{
					Content = new StringContent(rawJson, Encoding.UTF8, "application/json"),
				};
				httpRequest.Headers.Add(WebhookSigner.SignatureHeaderName, signature);

				using var response = await client.SendAsync(httpRequest);
				GatewayProcessorLog.SettlementWebhookDelivered(
					logger,
					webhookId,
					request.PaymentId,
					(int)response.StatusCode);
			}
		}
		catch (Exception ex)
		{
			GatewayProcessorLog.SettlementWebhookDeliveryFailed(logger, request.PaymentId, ex);
		}
	}
}

internal static partial class GatewayProcessorLog
{
	[LoggerMessage(
		Level = LogLevel.Warning,
		Message = "Simulated 503 outage for payment {PaymentId} (configured failure rate {FailureRatePercent}%).")]
	public static partial void SimulatedGatewayOutage(ILogger logger, string paymentId, int failureRatePercent);

	[LoggerMessage(
		Level = LogLevel.Information,
		Message = "Authorized payment {PaymentId} as gateway transaction {GatewayTransactionId} for {AmountCents} cents.")]
	public static partial void ChargeAuthorized(ILogger logger, string paymentId, string gatewayTransactionId, long amountCents);

	[LoggerMessage(
		Level = LogLevel.Warning,
		Message = "Dropped settlement webhook for payment {PaymentId} ({GatewayTransactionId}) due to Chaos configuration.")]
	public static partial void SettlementWebhookDroppedByChaos(ILogger logger, string paymentId, string gatewayTransactionId);

	[LoggerMessage(
		Level = LogLevel.Information,
		Message = "Delivered signed settlement webhook {WebhookId} for payment {PaymentId} with HTTP {StatusCode}.")]
	public static partial void SettlementWebhookDelivered(ILogger logger, string webhookId, string paymentId, int statusCode);

	[LoggerMessage(
		Level = LogLevel.Warning,
		Message = "Failed to deliver settlement webhook for payment {PaymentId}.")]
	public static partial void SettlementWebhookDeliveryFailed(ILogger logger, string paymentId, Exception exception);
}
