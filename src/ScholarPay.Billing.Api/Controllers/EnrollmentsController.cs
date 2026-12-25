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
	/// <summary>
	/// Retrieves student tuition enrollments and their installment schedules visible to the authenticated caller, sorted ascending by enrollment ID.
	/// </summary>
	/// <param name="cancellationToken">
	/// Cooperative cancellation token propagated to the MongoDB read query.
	/// </param>
	/// <returns>
	/// A read-only list of <see cref="StudentEnrollment"/> documents, including embedded installment schedules, integer-cent totals, and Autopay settings.
	/// </returns>
	/// <response code="200">
	/// Returns all enrollments accessible to the caller (all records for <c>Admin</c>, or only records matching the caller's payer ID for <c>Family</c>; empty list if none exist).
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
	/// <para><strong>Authentication &amp; Tenant Isolation:</strong> Requires the <c>FamilyOrAdmin</c> policy. <c>Admin</c> callers receive every enrollment; <c>Family</c> callers are filtered strictly by <c>PayerId == ClaimTypes.NameIdentifier</c> so families cannot enumerate other payers' enrollments.</para>
	/// <para><strong>Idempotency &amp; State:</strong> Read-only, safe, and idempotent with no database writes or broker events.</para>
	/// <para><strong>Rate Limits:</strong> No dedicated per-endpoint rate limiter is configured.</para>
	/// </remarks>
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

	/// <summary>
	/// Enables or disables Autopay for a student enrollment and optionally sets or preserves its default tokenized payment method.
	/// </summary>
	/// <param name="enrollmentId">
	/// Route identifier of the target student enrollment (for example, <c>ENR-001</c>).
	/// </param>
	/// <param name="request">
	/// Patch payload containing <c>AutopayEnabled</c> and an optional <c>DefaultPaymentMethodToken</c>.
	/// When provided, the token is trimmed and must pass <see cref="PiiRedactor.IsSafePaymentToken"/> (<c>tok_card_*</c> or <c>tok_ach_*</c>); raw PAN or bank numbers are rejected.
	/// Omitting or leaving the token blank preserves the enrollment's existing token, which must be valid whenever <c>AutopayEnabled</c> is <see langword="true"/>.
	/// </param>
	/// <param name="cancellationToken">
	/// Cooperative cancellation token propagated to MongoDB lookups and the atomic document update.
	/// </param>
	/// <returns>
	/// The updated <see cref="StudentEnrollment"/> document reflecting the persisted Autopay state.
	/// </returns>
	/// <response code="200">
	/// Autopay configuration updated and the post-update <see cref="StudentEnrollment"/> returned.
	/// </response>
	/// <response code="400">
	/// The supplied <c>DefaultPaymentMethodToken</c> fails PCI token format validation, or <c>AutopayEnabled</c> is <see langword="true"/> with no valid resolved token.
	/// </response>
	/// <response code="401">
	/// Missing, expired, or invalid bearer JWT.
	/// </response>
	/// <response code="403">
	/// Caller is a non-<c>Admin</c> user who does not own the enrollment, or the resolved payment method token is owned by a different payer in <c>payment_methods</c>.
	/// </response>
	/// <response code="404">
	/// No enrollment was found matching <paramref name="enrollmentId"/>.
	/// </response>
	/// <response code="413">
	/// Request body exceeds the global 1 MiB (<c>1,048,576</c>-byte) API hardening limit.
	/// </response>
	/// <response code="500">
	/// Unhandled persistence or infrastructure error, returned as RFC 7807 <see cref="ProblemDetails"/> with a correlated <c>traceId</c>.
	/// </response>
	/// <remarks>
	/// <para><strong>Authentication &amp; Ownership:</strong> Requires the <c>FamilyOrAdmin</c> policy. Non-<c>Admin</c> callers may update only enrollments matching their <see cref="ClaimTypes.NameIdentifier"/>, and cross-payer token attachment is blocked for all callers including <c>Admin</c>.</para>
	/// <para><strong>Idempotency:</strong> Naturally idempotent for repeated identical payloads via MongoDB <c>FindOneAndUpdateAsync</c>; does not require an <c>Idempotency-Key</c> header.</para>
	/// <para><strong>Rate Limits:</strong> No dedicated per-endpoint rate limiter beyond the global 1 MiB request body cap.</para>
	/// <para><strong>Async &amp; Event Side Effects:</strong> Persists only the enrollment document synchronously—does not charge an installment, publish RabbitMQ events, or broadcast SignalR updates. Enabling Autopay makes the enrollment's <c>Due</c> installments eligible for subsequent <c>POST /api/autopay/run</c> batch sweeps.</para>
	/// </remarks>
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

