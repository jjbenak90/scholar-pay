using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ScholarPay.Gateway.Mock.Domain;
using ScholarPay.Gateway.Mock.Services;
using ScholarPay.Shared.Chaos;

namespace ScholarPay.Gateway.Mock.Controllers;

[ApiController]
[AllowAnonymous]
[Route("api/chaos")]
public sealed class ChaosController(ChaosConfigStore chaosStore) : ControllerBase
{
	[HttpGet]
	[ProducesResponseType<ChaosSettings>(StatusCodes.Status200OK)]
	public ActionResult<ChaosSettings> GetChaosSettings() =>
		Ok(chaosStore.GetCurrent());

	[HttpPut]
	[ProducesResponseType<ChaosSettings>(StatusCodes.Status200OK)]
	[ProducesResponseType(StatusCodes.Status400BadRequest)]
	public ActionResult<ChaosSettings> UpdateChaosSettings([FromBody] ChaosSettings settings)
	{
		var validation = ChaosValidator.Validate(settings);
		if (!validation.IsValid)
		{
			return BadRequest(new { error = validation.ErrorMessage });
		}

		var updated = chaosStore.Update(settings, settings.UpdatedBy);
		return Ok(updated);
	}

	[HttpPost("reset")]
	[ProducesResponseType<ChaosSettings>(StatusCodes.Status200OK)]
	public ActionResult<ChaosSettings> ResetChaosSettings() =>
		Ok(chaosStore.Reset("admin"));
}
