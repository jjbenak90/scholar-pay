using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using MongoDB.Driver;
using ScholarPay.Billing.Api.Domain;
using ScholarPay.Billing.Api.Infrastructure;
using ScholarPay.Shared.Security;

namespace ScholarPay.Billing.Api.Controllers;

[ApiController]
[Authorize(Policy = AuthPolicies.FamilyOrAdmin)]
[Route("api/institutions")]
public sealed class InstitutionsController(BillingMongoContext mongoContext) : ControllerBase
{
	[HttpGet]
	[ProducesResponseType<IReadOnlyList<Institution>>(StatusCodes.Status200OK)]
	public async Task<ActionResult<IReadOnlyList<Institution>>> GetInstitutionsAsync(
		CancellationToken cancellationToken = default)
	{
		var institutions = await mongoContext.Institutions
			.Find(FilterDefinition<Institution>.Empty)
			.SortBy(i => i.Name)
			.ToListAsync(cancellationToken);

		return Ok(institutions);
	}
}

