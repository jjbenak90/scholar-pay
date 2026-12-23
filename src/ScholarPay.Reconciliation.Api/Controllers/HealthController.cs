using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ScholarPay.Shared;

namespace ScholarPay.Reconciliation.Api.Controllers;

public sealed record HealthResponse(string Status, string Service);

[ApiController]
[AllowAnonymous]
[Route("health")]
public sealed class HealthController : ControllerBase
{
	[HttpGet]
	[ProducesResponseType<HealthResponse>(StatusCodes.Status200OK)]
	public ActionResult<HealthResponse> GetHealth() =>
		Ok(new HealthResponse("healthy", ServiceNames.ReconciliationApi));
}

