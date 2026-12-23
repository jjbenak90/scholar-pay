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
