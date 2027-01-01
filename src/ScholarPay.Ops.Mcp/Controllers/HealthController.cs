using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ScholarPay.Shared;

namespace ScholarPay.Ops.Mcp.Controllers;

public sealed record OpsMcpHealthResponse(
	string Status,
	string Service,
	string Transport);

[ApiController]
[AllowAnonymous]
[Route("health")]
public sealed class HealthController : ControllerBase
{
	private const string StreamableHttpTransport = "streamable-http";

	/// <summary>
	/// Liveness probe confirming that the <c>ScholarPay.Ops.Mcp</c> HTTP process is running and ready to serve MCP requests at <c>/mcp</c>.
	/// </summary>
	/// <returns>
	/// An <see cref="OpsMcpHealthResponse"/> reporting status <c>healthy</c>, service identifier <see cref="ServiceNames.OpsMcp"/>, and active transport.
	/// </returns>
	/// <response code="200">
	/// Service process is alive and responding to HTTP traffic.
	/// </response>
	[HttpGet]
	[ProducesResponseType<OpsMcpHealthResponse>(StatusCodes.Status200OK)]
	public ActionResult<OpsMcpHealthResponse> GetHealth() =>
		Ok(new OpsMcpHealthResponse(
			Status: "healthy",
			Service: ServiceNames.OpsMcp,
			Transport: StreamableHttpTransport));
}
