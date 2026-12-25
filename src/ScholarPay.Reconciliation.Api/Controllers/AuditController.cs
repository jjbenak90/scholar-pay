using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ScholarPay.Reconciliation.Api.Domain;
using ScholarPay.Reconciliation.Api.Services;
using ScholarPay.Shared.Security;

namespace ScholarPay.Reconciliation.Api.Controllers;

[ApiController]
[Authorize(Policy = AuthPolicies.AdminOnly)]
[Route("api/audit")]
public sealed class AuditController(ReconciliationEngineService engineService) : ControllerBase
{
	private const int DefaultLimit = 100;

	[HttpGet]
	[ProducesResponseType<IReadOnlyList<AuditEntry>>(StatusCodes.Status200OK)]
	public async Task<ActionResult<IReadOnlyList<AuditEntry>>> GetAuditEntriesAsync(
		[FromQuery] string? paymentId = null,
		[FromQuery] int limit = DefaultLimit,
		CancellationToken cancellationToken = default)
	{
		var entries = await engineService.GetAuditEntriesAsync(paymentId, limit, cancellationToken);
		return Ok(entries);
	}
}
