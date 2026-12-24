using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using MongoDB.Driver;
using ScholarPay.Billing.Api.Domain;
using ScholarPay.Billing.Api.Infrastructure;
using ScholarPay.Billing.Api.Models;
using ScholarPay.Shared.Security;

namespace ScholarPay.Billing.Api.Controllers;

[ApiController]
[Authorize(Policy = AuthPolicies.FamilyOrAdmin)]
[Route("api/enrollments")]
public sealed class EnrollmentsController(BillingMongoContext mongoContext) : ControllerBase
{
	[HttpGet]
	[ProducesResponseType<IReadOnlyList<StudentEnrollment>>(StatusCodes.Status200OK)]
	public async Task<ActionResult<IReadOnlyList<StudentEnrollment>>> GetEnrollmentsAsync(
		CancellationToken cancellationToken = default)
	{
		var isAdmin = User.IsInRole(Roles.Admin);
		var payerId = User.FindFirstValue(ClaimTypes.NameIdentifier);

		var filter = isAdmin
			? FilterDefinition<StudentEnrollment>.Empty
			: Builders<StudentEnrollment>.Filter.Eq(e => e.PayerId, payerId ?? string.Empty);

		var enrollments = await mongoContext.Enrollments
			.Find(filter)
			.SortBy(e => e.Id)
			.ToListAsync(cancellationToken);

		return Ok(enrollments);
	}

	[HttpPatch("{enrollmentId}/autopay")]
	[ProducesResponseType<StudentEnrollment>(StatusCodes.Status200OK)]
	[ProducesResponseType(StatusCodes.Status400BadRequest)]
	[ProducesResponseType(StatusCodes.Status403Forbidden)]
	[ProducesResponseType(StatusCodes.Status404NotFound)]
	public async Task<ActionResult<StudentEnrollment>> UpdateAutopayAsync(
		string enrollmentId,
		[FromBody] UpdateAutopayRequest request,
		CancellationToken cancellationToken = default)
	{
		var enrollment = await mongoContext.Enrollments
			.Find(e => e.Id == enrollmentId)
			.FirstOrDefaultAsync(cancellationToken);

		if (enrollment is null)
		{
			return NotFound(new { error = $"Enrollment '{enrollmentId}' was not found." });
		}

		var callerId = User.FindFirstValue(ClaimTypes.NameIdentifier);
		var isAdmin = User.IsInRole(Roles.Admin);
		if (!isAdmin && !string.Equals(enrollment.PayerId, callerId, StringComparison.Ordinal))
		{
			return Forbid();
		}

		var incomingToken = string.IsNullOrWhiteSpace(request.DefaultPaymentMethodToken)
			? null
			: request.DefaultPaymentMethodToken.Trim();

		if (incomingToken is not null && !PiiRedactor.IsSafePaymentToken(incomingToken))
		{
			return BadRequest(new
			{
				error = "DefaultPaymentMethodToken must be a valid tokenized reference (tok_card_* or tok_ach_*). Raw card or bank numbers are not permitted.",
			});
		}

		var resolvedToken = incomingToken ?? enrollment.DefaultPaymentMethodToken;

		if (request.AutopayEnabled && !PiiRedactor.IsSafePaymentToken(resolvedToken))
		{
			return BadRequest(new
			{
				error = "Enabling Autopay requires a valid tokenized payment method (tok_card_* or tok_ach_*).",
			});
		}

		if (!string.IsNullOrWhiteSpace(resolvedToken))
		{
			var ownedByAnotherPayer = await mongoContext.PaymentMethods
				.Find(m => m.Token == resolvedToken && m.PayerId != enrollment.PayerId)
				.AnyAsync(cancellationToken);

			if (ownedByAnotherPayer)
			{
				return Forbid();
			}
		}

		var update = Builders<StudentEnrollment>.Update
			.Set(e => e.AutopayEnabled, request.AutopayEnabled)
			.Set(e => e.DefaultPaymentMethodToken, resolvedToken);

		var updated = await mongoContext.Enrollments.FindOneAndUpdateAsync(
			e => e.Id == enrollmentId,
			update,
			new FindOneAndUpdateOptions<StudentEnrollment> { ReturnDocument = ReturnDocument.After },
			cancellationToken);

		return Ok(updated);
	}
}

