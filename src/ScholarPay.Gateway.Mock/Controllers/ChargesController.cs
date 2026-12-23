using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ScholarPay.Gateway.Mock.Services;
using ScholarPay.Shared.Contracts;

namespace ScholarPay.Gateway.Mock.Controllers;

[ApiController]
[AllowAnonymous]
[Route("api/charges")]
public sealed class ChargesController(GatewayProcessorService processorService) : ControllerBase
{
	[HttpPost]
	[ProducesResponseType<GatewayChargeResponse>(StatusCodes.Status200OK)]
	[ProducesResponseType(StatusCodes.Status400BadRequest)]
	[ProducesResponseType(StatusCodes.Status503ServiceUnavailable)]
	public async Task<ActionResult<GatewayChargeResponse>> AuthorizeChargeAsync(
		[FromBody] GatewayChargeRequest request,
		CancellationToken cancellationToken = default)
	{
		var result = await processorService.ProcessChargeAsync(request, cancellationToken);

		return result.Status switch
		{
			GatewayChargeOutcomeStatus.Authorized => Ok(result.Response),
			GatewayChargeOutcomeStatus.ValidationFailed => BadRequest(new { error = result.ErrorMessage }),
			GatewayChargeOutcomeStatus.SimulatedOutage => StatusCode(
				StatusCodes.Status503ServiceUnavailable,
				new { error = result.ErrorMessage }),
			_ => StatusCode(StatusCodes.Status500InternalServerError, new { error = "Unexpected gateway outcome." }),
		};
	}
}
