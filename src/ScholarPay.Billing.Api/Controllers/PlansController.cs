using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using MongoDB.Driver;
using ScholarPay.Billing.Api.Domain;
using ScholarPay.Billing.Api.Infrastructure;
using ScholarPay.Billing.Api.Models;
using ScholarPay.Shared.Contracts;
using ScholarPay.Shared.Security;

namespace ScholarPay.Billing.Api.Controllers;

[ApiController]
[Authorize(Policy = AuthPolicies.FamilyOrAdmin)]
[Route("api/plans")]
public sealed class PlansController(BillingMongoContext mongoContext) : ControllerBase
{
	private const int ShortIdLength = 8;

	/// <summary>
	/// Retrieves configured tuition payment plan templates, optionally filtered by institution ID and sorted newest first.
	/// </summary>
	/// <param name="institutionId">
	/// Optional query parameter restricting results to a single educational institution (trimmed when supplied; ignored if blank).
	/// </param>
	/// <param name="cancellationToken">
	/// Cooperative cancellation token propagated to the MongoDB read query.
	/// </param>
	/// <returns>
	/// A read-only list of <see cref="PaymentPlanTemplate"/> records sorted descending by <c>CreatedAtUtc</c>.
	/// </returns>
	/// <response code="200">
	/// Returns all matching tuition plan templates (or an empty list if none exist for the filter).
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
	/// <para><strong>Authentication &amp; Visibility:</strong> Requires the <c>FamilyOrAdmin</c> policy. Returns shared institution plan templates containing no payer PII.</para>
	/// <para><strong>Idempotency &amp; Rate Limits:</strong> Safe, read-only, and idempotent with no database writes, broker events, or dedicated per-endpoint rate limits.</para>
	/// </remarks>
	[HttpGet]
	[ProducesResponseType<IReadOnlyList<PaymentPlanTemplate>>(StatusCodes.Status200OK)]
	public async Task<ActionResult<IReadOnlyList<PaymentPlanTemplate>>> GetPlansAsync(
		[FromQuery] string? institutionId = null,
		CancellationToken cancellationToken = default)
	{
		var filter = string.IsNullOrWhiteSpace(institutionId)
			? FilterDefinition<PaymentPlanTemplate>.Empty
			: Builders<PaymentPlanTemplate>.Filter.Eq(p => p.InstitutionId, institutionId.Trim());

		var plans = await mongoContext.PaymentPlans
			.Find(filter)
			.SortByDescending(p => p.CreatedAtUtc)
			.ToListAsync(cancellationToken);

		return Ok(plans);
	}

	/// <summary>
	/// Creates a new USD tuition payment plan template for an existing K-12 or Higher-Ed institution.
	/// </summary>
	/// <param name="request">
	/// Plan template payload specifying required <c>InstitutionId</c> and <c>Name</c>, optional <c>Description</c>, integer-cent <c>TotalTuitionCents</c> (<c>&gt; 0</c>), <c>EnrollmentFeeCents</c> (<c>&gt;= 0</c>, no <see cref="long"/> overflow), <c>InstallmentCount</c> (<c>1</c> to <c>24</c> inclusive, with <c>TotalTuitionCents + EnrollmentFeeCents &gt;= InstallmentCount</c>), and <c>AllowAutopay</c>.
	/// </param>
	/// <param name="cancellationToken">
	/// Cooperative cancellation token propagated to the institution existence check and MongoDB insert.
	/// </param>
	/// <returns>
	/// The newly persisted <see cref="PaymentPlanTemplate"/> with a generated <c>PLAN-*</c> identifier, <c>USD</c> currency, and UTC creation timestamp.
	/// </returns>
	/// <response code="201">
	/// Plan template created. Returns the persisted <see cref="PaymentPlanTemplate"/> and a <c>Location</c> header pointing to <c>/api/plans/{planId}</c>.
	/// </response>
	/// <response code="400">
	/// Request failed <see cref="BillingValidation.ValidateCreatePlan"/> (blank <c>InstitutionId</c> or <c>Name</c>, non-positive tuition, negative fee, <c>InstallmentCount</c> outside <c>1..24</c>, integer-cent overflow, or total cents smaller than <c>InstallmentCount</c>).
	/// </response>
	/// <response code="401">
	/// Missing, expired, or invalid bearer JWT.
	/// </response>
	/// <response code="403">
	/// Authenticated caller lacks the <c>Admin</c> role required by the method-level <c>AdminOnly</c> policy (for example, a <c>Family</c> caller).
	/// </response>
	/// <response code="404">
	/// No institution exists matching the trimmed <c>InstitutionId</c>.
	/// </response>
	/// <response code="413">
	/// Request body exceeds the global 1 MiB (<c>1,048,576</c>-byte) API hardening limit.
	/// </response>
	/// <response code="500">
	/// Unhandled persistence or infrastructure error, returned as RFC 7807 <see cref="ProblemDetails"/> with a correlated <c>traceId</c>.
	/// </response>
	/// <remarks>
	/// <para><strong>Authentication:</strong> Elevates the controller policy to <c>AdminOnly</c> via method-level <c>[Authorize(Policy = AuthPolicies.AdminOnly)]</c>.</para>
	/// <para><strong>Idempotency:</strong> Not idempotent—does not require or enforce an <c>Idempotency-Key</c> header; every valid POST generates a new unique <c>PLAN-*</c> document.</para>
	/// <para><strong>Currency &amp; Side Effects:</strong> Always persists <c>Currency = USD</c>, performs a synchronous MongoDB insert only, emits no RabbitMQ events or SignalR messages, and does not retroactively modify existing student enrollments.</para>
	/// <para><strong>Rate Limits:</strong> No dedicated per-endpoint rate limiter beyond the global 1 MiB request body cap.</para>
	/// </remarks>
	[HttpPost]
	[Authorize(Policy = AuthPolicies.AdminOnly)]
	[ProducesResponseType<PaymentPlanTemplate>(StatusCodes.Status201Created)]
	[ProducesResponseType(StatusCodes.Status400BadRequest)]
	[ProducesResponseType(StatusCodes.Status404NotFound)]
	public async Task<ActionResult<PaymentPlanTemplate>> CreatePlanAsync(
		[FromBody] CreatePlanTemplateRequest request,
		CancellationToken cancellationToken = default)
	{
		var validation = BillingValidation.ValidateCreatePlan(
			request.InstitutionId,
			request.Name,
			request.TotalTuitionCents,
			request.EnrollmentFeeCents,
			request.InstallmentCount);

		if (!validation.IsValid)
		{
			return BadRequest(new { error = validation.ErrorMessage });
		}

		var institutionId = request.InstitutionId.Trim();
		var institutionExists = await mongoContext.Institutions
			.Find(i => i.Id == institutionId)
			.AnyAsync(cancellationToken);

		if (!institutionExists)
		{
			return NotFound(new { error = $"Institution '{institutionId}' was not found." });
		}

		var plan = new PaymentPlanTemplate(
			Id: $"{IdPrefixes.Plan}{Guid.NewGuid().ToString("N")[..ShortIdLength].ToUpperInvariant()}",
			InstitutionId: institutionId,
			Name: request.Name.Trim(),
			Description: request.Description?.Trim() ?? string.Empty,
			TotalTuitionCents: request.TotalTuitionCents,
			EnrollmentFeeCents: request.EnrollmentFeeCents,
			InstallmentCount: request.InstallmentCount,
			Currency: CurrencyCodes.Usd,
			AllowAutopay: request.AllowAutopay,
			CreatedAtUtc: DateTimeOffset.UtcNow);

		await mongoContext.PaymentPlans.InsertOneAsync(plan, cancellationToken: cancellationToken);
		return Created($"/api/plans/{plan.Id}", plan);
	}
}

