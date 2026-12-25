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

	[HttpGet]
	[ProducesResponseType<HealthResponse>(StatusCodes.Status200OK)]
	public ActionResult<HealthResponse> GetHealth() =>
		Ok(new HealthResponse("healthy", ServiceNames.ReconciliationApi));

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
