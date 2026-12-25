using System.Diagnostics;
using System.Text.Json;
using MassTransit;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using MongoDB.Driver;
using ScholarPay.Billing.Api.Domain;
using ScholarPay.Shared.Contracts;
using ScholarPay.Shared.Observability;

namespace ScholarPay.Billing.Api.Infrastructure;

public sealed class OutboxPublisherService(
	BillingMongoContext mongoContext,
	IServiceScopeFactory scopeFactory,
	ScholarPayMetrics metrics,
	MessagingOptions options,
	ILogger<OutboxPublisherService> logger) : BackgroundService
{
	private const int OutboxBatchSize = 20;
	private const int W3CTraceIdHexLength = 32;
	private static readonly JsonSerializerOptions SerializerOptions = new(JsonSerializerDefaults.Web);

	protected override async Task ExecuteAsync(CancellationToken stoppingToken)
	{
		if (options.SkipOutboxPublisher)
		{
			OutboxPublisherLog.OutboxPublisherSkipped(logger);
			return;
		}

		OutboxPublisherLog.OutboxPublisherStarted(logger, options.OutboxPollIntervalMs);
		var pollDelay = TimeSpan.FromMilliseconds(options.OutboxPollIntervalMs);

		while (!stoppingToken.IsCancellationRequested)
		{
			try
			{
				await PublishPendingBatchAsync(stoppingToken);
			}
			catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
			{
				break;
			}
			catch (Exception ex)
			{
				OutboxPublisherLog.OutboxPollFailed(logger, ex);
			}

			try
			{
				await Task.Delay(pollDelay, stoppingToken);
			}
			catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
			{
				break;
			}
		}
	}

	private async Task PublishPendingBatchAsync(CancellationToken cancellationToken)
	{
		var pending = await mongoContext.OutboxMessages
			.Find(m => m.PublishedAtUtc == null && m.DeadLetteredAtUtc == null)
			.SortBy(m => m.CreatedAtUtc)
			.Limit(OutboxBatchSize)
			.ToListAsync(cancellationToken);

		if (pending.Count == 0)
		{
			return;
		}

		using var scope = scopeFactory.CreateScope();
		var publishEndpoint = scope.ServiceProvider.GetRequiredService<IPublishEndpoint>();

		foreach (var message in pending)
		{
			await PublishSingleMessageAsync(message, publishEndpoint, cancellationToken);
		}
	}

	private async Task PublishSingleMessageAsync(
		OutboxMessage message,
		IPublishEndpoint publishEndpoint,
		CancellationToken cancellationToken)
	{
		var parentContext = TryCreateParentActivityContext(message.TraceId);
		using var activity = parentContext.HasValue
			? metrics.ActivitySource.StartActivity("outbox.publish", ActivityKind.Producer, parentContext.Value)
			: metrics.ActivitySource.StartActivity("outbox.publish", ActivityKind.Producer);
		activity?.SetTag("outbox.id", message.Id);
		activity?.SetTag("outbox.event_type", message.EventType);

		try
		{
			if (!string.Equals(
				message.EventType,
				OutboxMessage.PaymentRequestedEventType,
				StringComparison.Ordinal))
			{
				var reason = $"Unknown outbox event type '{message.EventType}'.";
				OutboxPublisherLog.UnknownOutboxEventType(logger, message.Id, message.EventType);
				await QuarantinePoisonPillAsync(message.Id, reason, cancellationToken);
				return;
			}

			PaymentRequested? paymentRequested;
			try
			{
				paymentRequested = JsonSerializer.Deserialize<PaymentRequested>(
					message.PayloadJson,
					SerializerOptions);
			}
			catch (JsonException jsonEx)
			{
				OutboxPublisherLog.MalformedOutboxPayload(logger, message.Id);
				await QuarantinePoisonPillAsync(message.Id, $"Malformed JSON payload: {jsonEx.Message}", cancellationToken);
				return;
			}

			if (paymentRequested is null)
			{
				OutboxPublisherLog.MalformedOutboxPayload(logger, message.Id);
				await QuarantinePoisonPillAsync(message.Id, "Outbox payload deserialized to null.", cancellationToken);
				return;
			}

			activity?.SetTag("payment.id", paymentRequested.PaymentId);
			await publishEndpoint.Publish(paymentRequested, cancellationToken);
			await MarkPublishedAsync(message.Id, cancellationToken);

			OutboxPublisherLog.OutboxMessagePublished(
				logger,
				message.Id,
				message.EventType,
				paymentRequested.PaymentId);
		}
		catch (Exception ex) when (ex is not OperationCanceledException)
		{
			var nextAttemptCount = message.PublishAttempts + 1;
			if (nextAttemptCount >= OutboxMessage.MaxPublishAttempts)
			{
				await QuarantinePoisonPillAsync(message.Id, ex.Message, cancellationToken);
				OutboxPublisherLog.OutboxMessageDeadLettered(
					logger,
					message.Id,
					message.EventType,
					nextAttemptCount,
					ex);
				return;
			}

			await IncrementAttemptsAsync(message.Id, ex.Message, cancellationToken);
			OutboxPublisherLog.OutboxPublishFailed(logger, message.Id, message.EventType, ex);
		}
	}

	private Task<UpdateResult> MarkPublishedAsync(string outboxId, CancellationToken cancellationToken) =>
		mongoContext.OutboxMessages.UpdateOneAsync(
			m => m.Id == outboxId,
			Builders<OutboxMessage>.Update
				.Set(m => m.PublishedAtUtc, DateTimeOffset.UtcNow)
				.Set(m => m.LastError, null)
				.Inc(m => m.PublishAttempts, 1),
			cancellationToken: cancellationToken);

	private Task<UpdateResult> IncrementAttemptsAsync(
		string outboxId,
		string errorMessage,
		CancellationToken cancellationToken) =>
		mongoContext.OutboxMessages.UpdateOneAsync(
			m => m.Id == outboxId,
			Builders<OutboxMessage>.Update
				.Inc(m => m.PublishAttempts, 1)
				.Set(m => m.LastError, errorMessage),
			cancellationToken: cancellationToken);

	private Task<UpdateResult> QuarantinePoisonPillAsync(
		string outboxId,
		string errorMessage,
		CancellationToken cancellationToken) =>
		mongoContext.OutboxMessages.UpdateOneAsync(
			m => m.Id == outboxId,
			Builders<OutboxMessage>.Update
				.Inc(m => m.PublishAttempts, 1)
				.Set(m => m.DeadLetteredAtUtc, DateTimeOffset.UtcNow)
				.Set(m => m.LastError, errorMessage),
			cancellationToken: cancellationToken);

	private static ActivityContext? TryCreateParentActivityContext(string? traceId)
	{
		if (string.IsNullOrWhiteSpace(traceId) || traceId.Length != W3CTraceIdHexLength)
		{
			return null;
		}

		try
		{
			var parsedTraceId = ActivityTraceId.CreateFromString(traceId.AsSpan());
			if (parsedTraceId == default)
			{
				return null;
			}

			return new ActivityContext(parsedTraceId, ActivitySpanId.CreateRandom(), ActivityTraceFlags.Recorded);
		}
		catch (ArgumentOutOfRangeException)
		{
			return null;
		}
	}
}

internal static partial class OutboxPublisherLog
{
	[LoggerMessage(Level = LogLevel.Information, Message = "Outbox publisher skipped by configuration.")]
	public static partial void OutboxPublisherSkipped(ILogger logger);

	[LoggerMessage(Level = LogLevel.Information, Message = "Outbox publisher started with {PollIntervalMs}ms interval.")]
	public static partial void OutboxPublisherStarted(ILogger logger, int pollIntervalMs);

	[LoggerMessage(Level = LogLevel.Information, Message = "Published outbox message {OutboxId} ({EventType}) for payment {PaymentId}.")]
	public static partial void OutboxMessagePublished(ILogger logger, string outboxId, string eventType, string paymentId);

	[LoggerMessage(Level = LogLevel.Warning, Message = "Quarantining unknown outbox event type {EventType} on message {OutboxId}.")]
	public static partial void UnknownOutboxEventType(ILogger logger, string outboxId, string eventType);

	[LoggerMessage(Level = LogLevel.Warning, Message = "Quarantining outbox message {OutboxId} due to empty or malformed payload.")]
	public static partial void MalformedOutboxPayload(ILogger logger, string outboxId);

	[LoggerMessage(Level = LogLevel.Warning, Message = "Failed to publish outbox message {OutboxId} ({EventType}); will retry.")]
	public static partial void OutboxPublishFailed(ILogger logger, string outboxId, string eventType, Exception exception);

	[LoggerMessage(Level = LogLevel.Error, Message = "Quarantined poison-pill outbox message {OutboxId} ({EventType}) after {AttemptCount} failed attempts.")]
	public static partial void OutboxMessageDeadLettered(
		ILogger logger,
		string outboxId,
		string eventType,
		int attemptCount,
		Exception exception);

	[LoggerMessage(Level = LogLevel.Warning, Message = "Outbox polling iteration failed; retrying on next tick.")]
	public static partial void OutboxPollFailed(ILogger logger, Exception exception);
}
