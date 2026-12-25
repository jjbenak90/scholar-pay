using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using MongoDB.Bson;
using ScholarPay.Reconciliation.Api.Infrastructure;
using ScholarPay.Shared;

namespace ScholarPay.Reconciliation.Api.Controllers;

public sealed record HealthResponse(string Status, string Service);

public sealed record ReadinessResponse(string Status, string Service, string Dependencies);

[ApiController]
[AllowAnonymous]
[Route("health")]
public sealed class HealthController(ReconciliationMongoContext mongoContext) : ControllerBase
{
	private static readonly TimeSpan ReadinessPingTimeout = TimeSpan.FromSeconds(2);
	private static readonly BsonDocument PingCommand = new("ping", 1);

	/// <summary>
	/// Liveness probe confirming that the <c>ScholarPay.Reconciliation.Api</c> HTTP process is running and serving requests.
	/// </summary>
	/// <returns>
	/// A <see cref="HealthResponse"/> reporting status <c>healthy</c> and service identifier <see cref="ServiceNames.ReconciliationApi"/>.
	/// </returns>
	/// <response code="200">
	/// Service process is alive and responding to HTTP traffic.
	/// </response>
	/// <remarks>
	/// <para><strong>Authentication:</strong> Decorated with <c>[AllowAnonymous]</c> so Docker healthchecks, orchestrators, and load balancers can poll without a JWT.</para>
	/// <para><strong>Idempotency &amp; Side Effects:</strong> Safe, idempotent, and strictly in-memory—performs zero MongoDB, RabbitMQ, or <c>Gateway.Mock</c> I/O and returns <c>200</c> even when dependencies are degraded (use <c>GET /health/ready</c> for live database readiness).</para>
	/// <para><strong>Rate Limits:</strong> No dedicated per-endpoint rate limiter is configured.</para>
	/// </remarks>
	[HttpGet]
	[ProducesResponseType<HealthResponse>(StatusCodes.Status200OK)]
	public ActionResult<HealthResponse> GetHealth() =>
		Ok(new HealthResponse("healthy", ServiceNames.ReconciliationApi));

	/// <summary>
	/// Readiness probe actively verifying live MongoDB connectivity for <c>ScholarPay.Reconciliation.Api</c> with a 2-second bounded <c>ping</c> command.
	/// </summary>
	/// <param name="cancellationToken">
	/// Cooperative cancellation token linked with the internal 2-second <c>ReadinessPingTimeout</c>.
	/// Caller-initiated cancellation propagates normally, whereas timeout expirations and MongoDB driver errors are mapped to <c>503 Service Unavailable</c>.
	/// </param>
	/// <returns>
	/// A <see cref="ReadinessResponse"/> reporting <c>ready</c>, <see cref="ServiceNames.ReconciliationApi"/>, and <c>mongodb:ok</c> when MongoDB responds within the deadline.
	/// </returns>
	/// <response code="200">
	/// MongoDB responded to <c>{ ping: 1 }</c> within 2 seconds; the service is ready to ingest webhooks and serve reconciliation queries.
	/// </response>
	/// <response code="503">
	/// MongoDB was unreachable, returned an error, or timed out after 2 seconds; returned as RFC 7807 <see cref="ProblemDetails"/> with a correlated <c>traceId</c>.
	/// </response>
	/// <remarks>
	/// <para><strong>Authentication:</strong> Decorated with <c>[AllowAnonymous]</c> for container orchestration and infrastructure readiness probes.</para>
	/// <para><strong>Idempotency &amp; Side Effects:</strong> Safe, read-only, and idempotent. Executes a live MongoDB <c>{ ping: 1 }</c> command per request with no state writes, audit entries, or broker messages; does not probe RabbitMQ or <c>Gateway.Mock</c>.</para>
	/// <para><strong>Rate Limits:</strong> No dedicated per-endpoint rate limiter is configured; poll at standard readiness intervals to avoid excess database pings.</para>
	/// </remarks>
	[HttpGet("ready")]
	[ProducesResponseType<ReadinessResponse>(StatusCodes.Status200OK)]
	[ProducesResponseType<ProblemDetails>(StatusCodes.Status503ServiceUnavailable)]
	public async Task<ActionResult<ReadinessResponse>> GetReadinessAsync(
		CancellationToken cancellationToken = default)
	{
		using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
		timeoutCts.CancelAfter(ReadinessPingTimeout);

		try
		{
			await mongoContext.Database.RunCommandAsync<BsonDocument>(
				PingCommand,
				cancellationToken: timeoutCts.Token);

			return Ok(new ReadinessResponse("ready", ServiceNames.ReconciliationApi, "mongodb:ok"));
		}
		catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
		{
			return Problem(
				title: "Service dependency unavailable",
				detail: "MongoDB readiness check failed.",
				statusCode: StatusCodes.Status503ServiceUnavailable);
		}
	}
}
