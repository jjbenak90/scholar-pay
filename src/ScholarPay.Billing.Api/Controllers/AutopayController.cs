using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using MongoDB.Driver;
using ScholarPay.Billing.Api.Domain;
using ScholarPay.Billing.Api.Infrastructure;
using ScholarPay.Billing.Api.Models;
using ScholarPay.Billing.Api.Services;
using ScholarPay.Shared.Security;

namespace ScholarPay.Billing.Api.Controllers;

[ApiController]
[Authorize(Policy = AuthPolicies.AdminOnly)]
[Route("api/autopay")]
public sealed class AutopayController(
	BillingMongoContext mongoContext,
	PaymentSubmissionService submissionService) : ControllerBase
{
	/// <summary>
	/// Executes an Autopay batch sweep that submits payments for every <c>Due</c> installment across all Autopay-enabled enrollments with a saved tokenized payment method.
	/// </summary>
	/// <param name="cancellationToken">
	/// Cooperative cancellation token propagated to MongoDB queries and each underlying <see cref="PaymentSubmissionService.SubmitAsync"/> transaction.
	/// Canceling mid-batch halts remaining installments while preserving any installment transactions already committed.
	/// </param>
	/// <returns>
	/// An <see cref="AutopayBatchResult"/> reporting newly queued payment counts, skipped installment counts, and created payment IDs.
	/// </returns>
	/// <response code="200">
	/// Batch sweep completed. Returns <see cref="AutopayBatchResult"/> with <c>QueuedCount</c>, <c>SkippedCount</c>, and <c>PaymentIds</c> (which may be empty if no eligible <c>Due</c> installments remain).
	/// </response>
	/// <response code="401">
	/// Missing, expired, or invalid bearer JWT.
	/// </response>
	/// <response code="403">
	/// Authenticated caller lacks the <c>Admin</c> role required by the <c>AdminOnly</c> policy (e.g., a <c>Family</c> caller).
	/// </response>
	/// <response code="500">
	/// Unhandled persistence or infrastructure error, returned as RFC 7807 <see cref="ProblemDetails"/> with a correlated <c>traceId</c>.
	/// </response>
	/// <remarks>
	/// <para><strong>Authentication:</strong> Requires the <c>AdminOnly</c> policy (used by the Admin Portal and by <c>Payments.Worker</c>'s <c>AutopaySchedulerService</c>). Resolves <c>CallerId</c> from <see cref="ClaimTypes.NameIdentifier"/> (defaulting to <c>autopay-system</c>) and submits with <c>IsAdmin = true</c>.</para>
	/// <para><strong>Eligibility Constraints:</strong> Targets only enrollments where <c>AutopayEnabled</c> is <see langword="true"/> and <c>DefaultPaymentMethodToken</c> is non-blank, and only installments currently in <c>Due</c> status (<c>Upcoming</c>, <c>Failed</c>, <c>Processing</c>, and <c>Paid</c> installments are skipped).</para>
	/// <para><strong>Idempotency:</strong> Requires no caller-supplied <c>Idempotency-Key</c> header; deterministically generates <c>autopay-{enrollmentId}-inst-{installmentNumber}</c> per installment so repeated or overlapping batch triggers count already-submitted installments under <c>SkippedCount</c> instead of double-charging.</para>
	/// <para><strong>Rate Limits:</strong> No dedicated rate limiter is configured; concurrent batch invocations are serialized per installment by MongoDB atomic status locks and unique idempotency indexes.</para>
	/// <para><strong>Async &amp; Event Side Effects:</strong> Each newly queued payment commits a MongoDB replica-set transaction that transitions the installment to <c>Processing</c>, inserts a <c>Pending</c> payment and idempotency record, and writes a Transactional Outbox entry for <c>PaymentRequested</c>, which <c>OutboxPublisherService</c> publishes asynchronously to RabbitMQ for <c>Payments.Worker</c>.</para>
	/// </remarks>
	[HttpPost("run")]
	[ProducesResponseType<AutopayBatchResult>(StatusCodes.Status200OK)]
	public async Task<ActionResult<AutopayBatchResult>> RunAutopayBatchAsync(
		CancellationToken cancellationToken = default)
	{
		var callerId = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? "autopay-system";
		var eligibleEnrollments = await mongoContext.Enrollments
			.Find(e => e.AutopayEnabled && e.DefaultPaymentMethodToken != null)
			.ToListAsync(cancellationToken);

		var paymentIds = new List<string>();
		var queuedCount = 0;
		var skippedCount = 0;

		foreach (var enrollment in eligibleEnrollments)
		{
			if (string.IsNullOrWhiteSpace(enrollment.DefaultPaymentMethodToken))
			{
				continue;
			}

			var dueInstallments = enrollment.Installments
				.Where(i => string.Equals(i.Status, InstallmentStatuses.Due, StringComparison.Ordinal));

			foreach (var installment in dueInstallments)
			{
				var idempotencyKey = $"autopay-{enrollment.Id}-inst-{installment.InstallmentNumber}";
				var command = new PaymentSubmissionCommand(
					IdempotencyKey: idempotencyKey,
					EnrollmentId: enrollment.Id,
					InstallmentNumber: installment.InstallmentNumber,
					PaymentMethodToken: enrollment.DefaultPaymentMethodToken,
					CallerId: callerId,
					IsAdmin: true);

				var result = await submissionService.SubmitAsync(command, cancellationToken);
				if (result.Status == PaymentSubmissionStatus.Created && result.Payment is not null)
				{
					queuedCount++;
					paymentIds.Add(result.Payment.Id);
				}
				else
				{
					skippedCount++;
				}
			}
		}

		return Ok(new AutopayBatchResult(queuedCount, skippedCount, paymentIds));
	}
}
