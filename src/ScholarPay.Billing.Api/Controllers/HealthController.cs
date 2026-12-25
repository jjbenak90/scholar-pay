using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using MongoDB.Bson;
using ScholarPay.Billing.Api.Infrastructure;
using ScholarPay.Shared;

namespace ScholarPay.Billing.Api.Controllers;

public sealed record HealthResponse(string Status, string Service);

public sealed record ReadinessResponse(string Status, string Service, string Dependencies);

[ApiController]
[AllowAnonymous]
[Route("health")]
public sealed class HealthController(BillingMongoContext mongoContext) : ControllerBase
{
	private static readonly TimeSpan ReadinessPingTimeout = TimeSpan.FromSeconds(2);
	private static readonly BsonDocument PingCommand = new("ping", 1);

	/// <summary>
	/// Liveness probe confirming that the <c>ScholarPay.Billing.Api</c> process is up and serving HTTP requests.
	/// </summary>
	/// <returns>
	/// A <see cref="HealthResponse"/> containing status <c>healthy</c> and the service identifier <see cref="ServiceNames.BillingApi"/>.
	/// </returns>
	/// <response code="200">
	/// Service process is alive and responding to HTTP requests.
	/// </response>
	/// <remarks>
	/// <para><strong>Authentication:</strong> Decorated with <c>[AllowAnonymous]</c> so Docker healthchecks, orchestrators, and load balancers can poll without a JWT.</para>
	/// <para><strong>Idempotency &amp; Side Effects:</strong> Safe, idempotent, and strictly in-memory—performs zero MongoDB or RabbitMQ I/O and returns <c>200</c> even when downstream dependencies are unavailable (use <c>GET /health/ready</c> for dependency checks).</para>
	/// <para><strong>Rate Limits:</strong> No dedicated rate limiter is configured.</para>
	/// </remarks>
	[HttpGet]
	[ProducesResponseType<HealthResponse>(StatusCodes.Status200OK)]
	public ActionResult<HealthResponse> GetHealth() =>
		Ok(new HealthResponse("healthy", ServiceNames.BillingApi));

	/// <summary>
	/// Readiness probe verifying live MongoDB connectivity for <c>ScholarPay.Billing.Api</c> using a 2-second bounded <c>ping</c> command.
	/// </summary>
	/// <param name="cancellationToken">
	/// Cooperative cancellation token linked with the internal 2-second <c>ReadinessPingTimeout</c>.
	/// Caller-triggered cancellation propagates normally; timeout expirations and MongoDB driver faults are caught and mapped to <c>503 Service Unavailable</c>.
	/// </param>
	/// <returns>
	/// A <see cref="ReadinessResponse"/> reporting <c>ready</c>, <see cref="ServiceNames.BillingApi"/>, and <c>mongodb:ok</c> when the database ping succeeds.
	/// </returns>
	/// <response code="200">
	/// MongoDB responded to <c>{ ping: 1 }</c> within 2 seconds; the service is ready to accept billing traffic.
	/// </response>
	/// <response code="503">
	/// MongoDB was unreachable, returned an error, or timed out after 2 seconds; returned as RFC 7807 <see cref="ProblemDetails"/> with a correlated <c>traceId</c>.
	/// </response>
	/// <remarks>
	/// <para><strong>Authentication:</strong> Decorated with <c>[AllowAnonymous]</c> for container orchestration and infrastructure readiness probes.</para>
	/// <para><strong>Idempotency &amp; Side Effects:</strong> Safe, read-only, and idempotent. Issues a live MongoDB <c>{ ping: 1 }</c> command per request with no state mutations or broker messages; does not probe RabbitMQ or external gateways.</para>
	/// <para><strong>Rate Limits:</strong> No dedicated rate limiter is configured; callers should poll at standard readiness intervals to avoid unnecessary database pings.</para>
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

			return Ok(new ReadinessResponse("ready", ServiceNames.BillingApi, "mongodb:ok"));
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
