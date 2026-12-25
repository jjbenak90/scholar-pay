using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ScholarPay.Shared;

namespace ScholarPay.Gateway.Mock.Controllers;

public sealed record HealthResponse(string Status, string Service);

[ApiController]
[AllowAnonymous]
[Route("health")]
public sealed class HealthController : ControllerBase
{
	/// <summary>
	/// Liveness probe confirming that the <c>ScholarPay.Gateway.Mock</c> HTTP process is running and accepting requests.
	/// </summary>
	/// <returns>
	/// A <see cref="HealthResponse"/> reporting status <c>healthy</c> and service identifier <see cref="ServiceNames.GatewayMock"/>.
	/// </returns>
	/// <response code="200">
	/// Service process is alive and responding to HTTP traffic.
	/// </response>
	/// <remarks>
	/// <para><strong>Authentication:</strong> Marked <c>[AllowAnonymous]</c> for container healthchecks, Docker Compose, and local readiness checks.</para>
	/// <para><strong>Chaos Isolation:</strong> Intentionally bypasses <c>ChaosConfigStore</c>—always returns <c>200 OK</c> immediately even when <c>GatewayFailureRatePercent</c> is <c>100%</c> or <c>GatewayLatencyMs</c> is elevated, preventing container restarts during Chaos experiments.</para>
	/// <para><strong>Idempotency &amp; Rate Limits:</strong> Safe, strictly in-memory, idempotent, emits no webhooks or broker events, and has no dedicated per-endpoint rate limiter.</para>
	/// </remarks>
	[HttpGet]
	[ProducesResponseType<HealthResponse>(StatusCodes.Status200OK)]
	public ActionResult<HealthResponse> GetHealth() =>
		Ok(new HealthResponse("healthy", ServiceNames.GatewayMock));
}

