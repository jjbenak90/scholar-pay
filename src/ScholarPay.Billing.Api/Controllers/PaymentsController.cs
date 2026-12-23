using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using MongoDB.Driver;
using ScholarPay.Billing.Api.Domain;
using ScholarPay.Billing.Api.Infrastructure;
using ScholarPay.Billing.Api.Models;
using ScholarPay.Billing.Api.Services;
using ScholarPay.Shared.Contracts;
using ScholarPay.Shared.Security;

namespace ScholarPay.Billing.Api.Controllers;

[ApiController]
[Authorize(Policy = AuthPolicies.FamilyOrAdmin)]
[Route("api/payments")]
public sealed class PaymentsController(
	PaymentSubmissionService submissionService,
	BillingMongoContext mongoContext) : ControllerBase
{
	private const string IdempotentReplayHeaderName = "X-Idempotent-Replay";

	[HttpGet]
	[ProducesResponseType<IReadOnlyList<PaymentRecord>>(StatusCodes.Status200OK)]
	public async Task<ActionResult<IReadOnlyList<PaymentRecord>>> GetPaymentsAsync(
		[FromQuery] string? enrollmentId = null,
		CancellationToken cancellationToken = default)
	{
		var filterBuilder = Builders<PaymentRecord>.Filter;
		var filters = new List<FilterDefinition<PaymentRecord>>();

		if (!User.IsInRole(Roles.Admin))
		{
			var payerId = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? string.Empty;
			filters.Add(filterBuilder.Eq(p => p.PayerId, payerId));
		}

		if (!string.IsNullOrWhiteSpace(enrollmentId))
		{
			filters.Add(filterBuilder.Eq(p => p.EnrollmentId, enrollmentId.Trim()));
		}

		var combinedFilter = filters.Count == 0
			? FilterDefinition<PaymentRecord>.Empty
			: filterBuilder.And(filters);

		var payments = await mongoContext.Payments
			.Find(combinedFilter)
			.SortByDescending(p => p.CreatedAtUtc)
			.ToListAsync(cancellationToken);

		return Ok(payments);
	}

	[HttpGet("{paymentId}")]
	[ProducesResponseType<PaymentRecord>(StatusCodes.Status200OK)]
	[ProducesResponseType(StatusCodes.Status403Forbidden)]
	[ProducesResponseType(StatusCodes.Status404NotFound)]
	public async Task<ActionResult<PaymentRecord>> GetPaymentByIdAsync(
		string paymentId,
		CancellationToken cancellationToken = default)
	{
		var payment = await mongoContext.Payments
			.Find(p => p.Id == paymentId)
			.FirstOrDefaultAsync(cancellationToken);

		if (payment is null)
		{
			return NotFound(new { error = $"Payment '{paymentId}' was not found." });
		}

		var callerId = User.FindFirstValue(ClaimTypes.NameIdentifier);
		if (!User.IsInRole(Roles.Admin)
			&& !string.Equals(payment.PayerId, callerId, StringComparison.Ordinal))
		{
			return Forbid();
		}

		return Ok(payment);
	}

	[HttpPost]
	[ProducesResponseType<SubmitPaymentResponse>(StatusCodes.Status202Accepted)]
	[ProducesResponseType<SubmitPaymentResponse>(StatusCodes.Status200OK)]
	[ProducesResponseType(StatusCodes.Status400BadRequest)]
	[ProducesResponseType(StatusCodes.Status403Forbidden)]
	[ProducesResponseType(StatusCodes.Status404NotFound)]
	[ProducesResponseType(StatusCodes.Status409Conflict)]
	public async Task<ActionResult<SubmitPaymentResponse>> SubmitPaymentAsync(
		[FromHeader(Name = HeaderNames.IdempotencyKey)] string? idempotencyKey,
		[FromBody] SubmitPaymentRequest request,
		CancellationToken cancellationToken = default)
	{
		var callerId = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? string.Empty;
		var command = new PaymentSubmissionCommand(
			IdempotencyKey: idempotencyKey ?? string.Empty,
			EnrollmentId: request.EnrollmentId,
			InstallmentNumber: request.InstallmentNumber,
			PaymentMethodToken: request.PaymentMethodToken,
			CallerId: callerId,
			IsAdmin: User.IsInRole(Roles.Admin));

		var result = await submissionService.SubmitAsync(command, cancellationToken);

		return MapSubmissionResult(result);
	}

	private ActionResult<SubmitPaymentResponse> MapSubmissionResult(PaymentSubmissionResult result)
	{
		switch (result.Status)
		{
			case PaymentSubmissionStatus.Created:
				return Accepted(
					$"/api/payments/{result.Payment!.Id}",
					new SubmitPaymentResponse(result.Payment, Replayed: false));

			case PaymentSubmissionStatus.Replayed:
				Response.Headers[IdempotentReplayHeaderName] = "true";
				return Ok(new SubmitPaymentResponse(result.Payment!, Replayed: true));

			case PaymentSubmissionStatus.ValidationFailed:
				return BadRequest(new { error = result.ErrorMessage });

			case PaymentSubmissionStatus.NotFound:
				return NotFound(new { error = result.ErrorMessage });

			case PaymentSubmissionStatus.Forbidden:
				return Forbid();

			case PaymentSubmissionStatus.IdempotencyConflict:
			case PaymentSubmissionStatus.InstallmentNotPayable:
				return Conflict(new { error = result.ErrorMessage });

			default:
				return StatusCode(StatusCodes.Status500InternalServerError, new { error = "Unexpected payment state." });
		}
	}
}
