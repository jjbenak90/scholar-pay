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

