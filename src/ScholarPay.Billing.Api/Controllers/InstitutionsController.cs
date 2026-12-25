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
	/// <summary>
	/// Retrieves the catalog of configured K-12 and Higher-Ed educational institutions, sorted alphabetically by name.
	/// </summary>
	/// <param name="cancellationToken">
	/// Cooperative cancellation token propagated to the MongoDB read query.
	/// </param>
	/// <returns>
	/// A read-only list of <see cref="Institution"/> directory records sorted ascending by <c>Name</c>.
	/// </returns>
	/// <response code="200">
	/// Returns all configured institutions (including seeded demo K-12 and Higher-Ed institutions, or an empty list if none exist).
	/// </response>
	/// <response code="401">
	/// Missing, expired, or invalid bearer JWT.
	/// </response>
	/// <response code="403">
	/// Authenticated caller lacks a role permitted by the <c>FamilyOrAdmin</c> policy.
	/// </response>
	/// <response code="500">
	/// Unhandled persistence or infrastructure error, returned as RFC 7807 <see cref="ProblemDetails"/> with a correlated <c>traceId</c>.
	/// </response>
	/// <remarks>
	/// <para><strong>Authentication &amp; Visibility:</strong> Requires the <c>FamilyOrAdmin</c> policy. Returns shared institution directory metadata without payer-level filtering and contains no payer PII.</para>
	/// <para><strong>Idempotency &amp; State:</strong> Safe, read-only, and idempotent with no database writes or broker events.</para>
	/// <para><strong>Rate Limits:</strong> No dedicated per-endpoint rate limiter is configured.</para>
	/// </remarks>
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

