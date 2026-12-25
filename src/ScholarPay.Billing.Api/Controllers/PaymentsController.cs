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

	/// <summary>
	/// Lists payment records visible to the authenticated caller, optionally filtered by enrollment ID and sorted newest first.
	/// </summary>
	/// <param name="enrollmentId">
	/// Optional query parameter to restrict results to a single student enrollment (trimmed when supplied; ignored if blank).
	/// </param>
	/// <param name="cancellationToken">
	/// Cooperative cancellation token propagated to the MongoDB read query.
	/// </param>
	/// <returns>
	/// A read-only list of <see cref="PaymentRecord"/> entries sorted descending by <c>CreatedAtUtc</c>.
	/// </returns>
	/// <response code="200">
	/// Returns matching payment records scoped to the caller (all payers for <c>Admin</c>, or only the caller's <c>PayerId</c> for <c>Family</c>; empty list if none match).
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
	/// <para><strong>Authentication &amp; Tenant Isolation:</strong> Requires <c>FamilyOrAdmin</c>. Non-<c>Admin</c> callers always have <c>PayerId == ClaimTypes.NameIdentifier</c> AND-ed with any <paramref name="enrollmentId"/> filter, preventing cross-payer enumeration.</para>
	/// <para><strong>Idempotency &amp; Rate Limits:</strong> Safe, read-only, and idempotent with no database writes, broker events, or dedicated per-endpoint rate limits.</para>
	/// </remarks>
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

	/// <summary>
	/// Retrieves a single payment record by its identifier, enforcing payer ownership for non-Admin callers.
	/// </summary>
	/// <param name="paymentId">
	/// Route identifier of the target payment (for example, <c>PAY-A1B2C3D4</c>).
	/// </param>
	/// <param name="cancellationToken">
	/// Cooperative cancellation token propagated to the MongoDB lookup.
	/// </param>
	/// <returns>
	/// The matching <see cref="PaymentRecord"/> including current status, integer-cent amount, tokenized payment reference, and W3C <c>TraceId</c>.
	/// </returns>
	/// <response code="200">
	/// Returns the requested <see cref="PaymentRecord"/>.
	/// </response>
	/// <response code="401">
	/// Missing, expired, or invalid bearer JWT.
	/// </response>
	/// <response code="403">
	/// Authenticated non-<c>Admin</c> caller does not own the payment record (<c>payment.PayerId != ClaimTypes.NameIdentifier</c>).
	/// </response>
	/// <response code="404">
	/// No payment exists with the specified <paramref name="paymentId"/>.
	/// </response>
	/// <response code="500">
	/// Unhandled persistence or infrastructure error, returned as RFC 7807 <see cref="ProblemDetails"/> with a correlated <c>traceId</c>.
	/// </response>
	/// <remarks>
	/// <para><strong>Authentication &amp; Ownership:</strong> Requires <c>FamilyOrAdmin</c>. <c>Admin</c> callers may inspect any payment; <c>Family</c> callers are restricted to payments matching their <see cref="ClaimTypes.NameIdentifier"/>.</para>
	/// <para><strong>Idempotency &amp; Rate Limits:</strong> Safe, read-only, and idempotent with no database writes, broker events, or dedicated per-endpoint rate limits.</para>
	/// </remarks>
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

	/// <summary>
	/// Submits a tuition installment payment asynchronously using mandatory idempotency protection and a MongoDB Transactional Outbox boundary.
	/// </summary>
	/// <param name="idempotencyKey">
	/// Required <c>Idempotency-Key</c> HTTP request header (1 to 128 trimmed characters) uniquely identifying this logical payment attempt for the payer.
	/// Replaying the same key with an identical payload returns the cached original payment; reusing it with a different payload fails with <c>409 Conflict</c>.
	/// </param>
	/// <param name="request">
	/// Payment submission payload specifying required <c>EnrollmentId</c>, 1-based <c>InstallmentNumber</c> (<c>&gt;= 1</c>), and PCI-safe <c>PaymentMethodToken</c> (<c>tok_card_*</c> or <c>tok_ach_*</c>; raw PANs and bank numbers are rejected).
	/// </param>
	/// <param name="cancellationToken">
	/// Cooperative cancellation token propagated through validation, ownership lookups, and the MongoDB replica-set transaction.
	/// </param>
	/// <returns>
	/// A <see cref="SubmitPaymentResponse"/> wrapping the persisted <see cref="PaymentRecord"/> and a <c>Replayed</c> flag indicating whether the response was served from an existing idempotency record.
	/// </returns>
	/// <response code="202">
	/// New payment accepted for asynchronous processing (<c>Replayed = false</c>) with a <c>Location</c> header pointing to <c>/api/payments/{paymentId}</c>.
	/// </response>
	/// <response code="200">
	/// Idempotent replay detected for the same payer, <c>Idempotency-Key</c>, and SHA-256 request hash (<c>Replayed = true</c>). Sets the <c>X-Idempotent-Replay: true</c> response header and returns the original payment without creating a duplicate charge.
	/// </response>
	/// <response code="400">
	/// Missing or over-length (&gt; 128 chars) <c>Idempotency-Key</c> header, blank <c>EnrollmentId</c>, <c>InstallmentNumber &lt; 1</c>, or unsafe <c>PaymentMethodToken</c>.
	/// </response>
	/// <response code="401">
	/// Missing, expired, or invalid bearer JWT.
	/// </response>
	/// <response code="403">
	/// Non-<c>Admin</c> caller does not own the enrollment, or the supplied <c>PaymentMethodToken</c> belongs to a different payer in <c>payment_methods</c>.
	/// </response>
	/// <response code="404">
	/// The target enrollment or specified installment number does not exist.
	/// </response>
	/// <response code="409">
	/// Either the <c>Idempotency-Key</c> was already used by this payer with a different payload hash, or the target installment is not in a payable state (only <c>Due</c>, <c>Upcoming</c>, and <c>Failed</c> installments can be submitted; <c>Processing</c> and <c>Paid</c> installments are rejected).
	/// </response>
	/// <response code="413">
	/// Request body exceeds the global 1 MiB (<c>1,048,576</c>-byte) API hardening limit.
	/// </response>
	/// <response code="500">
	/// Unexpected submission state or unhandled persistence failure, returned with a correlated <c>traceId</c>.
	/// </response>
	/// <remarks>
	/// <para><strong>Authentication &amp; Tenant Isolation:</strong> Requires <c>FamilyOrAdmin</c>. Enforces enrollment ownership for <c>Family</c> callers and blocks cross-payer payment method tokens for all callers.</para>
	/// <para><strong>Idempotency &amp; Concurrency:</strong> Enforced per payer via MongoDB unique indexes on <c>(PayerId, IdempotencyKey)</c> and <c>(PayerId, IdempotencyKey, RequestHash)</c>, paired with an atomic installment status lock (<c>Due</c>/<c>Upcoming</c>/<c>Failed</c> -&gt; <c>Processing</c>) and bounded jittered retries on WiredTiger <c>WriteConflict (112)</c> errors.</para>
	/// <para><strong>Rate Limits:</strong> No dedicated per-endpoint rate limiter beyond the global 1 MiB body limit; duplicate rapid clicks are absorbed by the idempotency layer.</para>
	/// <para><strong>Async &amp; Event Side Effects:</strong> Atomically commits the installment lock, <c>Pending</c> <see cref="PaymentRecord"/>, <c>IdempotencyRecord</c>, and Transactional Outbox <c>PaymentRequested</c> message inside a single MongoDB <c>rs0</c> transaction. <c>OutboxPublisherService</c> asynchronously publishes <c>PaymentRequested</c> to RabbitMQ (preserving the W3C <c>traceId</c>) for <c>Payments.Worker</c>, which later emits <c>PaymentSucceeded</c> or <c>PaymentFailed</c> back to Billing to finalize installment state and broadcast SignalR live updates.</para>
	/// </remarks>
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
