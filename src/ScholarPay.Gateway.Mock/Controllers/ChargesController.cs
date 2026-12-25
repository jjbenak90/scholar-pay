using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ScholarPay.Gateway.Mock.Services;
using ScholarPay.Shared.Contracts;

namespace ScholarPay.Gateway.Mock.Controllers;

[ApiController]
[AllowAnonymous]
[Route("api/charges")]
public sealed class ChargesController(GatewayProcessorService processorService) : ControllerBase
{
	/// <summary>
	/// Simulates external payment processor authorization for a tuition charge and asynchronously dispatches HMAC-signed settlement webhook(s) governed by live Chaos settings.
	/// </summary>
	/// <param name="request">
	/// Charge request payload requiring a non-blank <c>PaymentId</c>, positive integer-cent <c>AmountCents</c> (<c>&gt; 0</c>), and PCI-safe <c>PaymentMethodToken</c> (<c>tok_card_*</c> or <c>tok_ach_*</c>; raw card/bank numbers are rejected), along with enrollment, institution, currency, and correlation fields.
	/// </param>
	/// <param name="cancellationToken">
	/// Cooperative cancellation token observed during simulated Chaos latency delays (<c>GatewayLatencyMs</c>); does not cancel background settlement webhook delivery once authorization succeeds.
	/// </param>
	/// <returns>
	/// A <see cref="GatewayChargeResponse"/> containing the generated <c>GW-*</c> transaction ID, requested <c>AuthorizedAmountCents</c>, <c>Authorized</c> status, and UTC authorization timestamp.
	/// </returns>
	/// <response code="200">
	/// Charge authorized. Returns <see cref="GatewayChargeResponse"/> synchronously while settlement webhook delivery (unless dropped by Chaos) proceeds asynchronously in the background.
	/// </response>
	/// <response code="400">
	/// Payload is null, <c>PaymentId</c> is blank, <c>AmountCents &lt;= 0</c>, or <c>PaymentMethodToken</c> fails PCI token format validation (<c>tok_card_*</c> / <c>tok_ach_*</c>).
	/// </response>
	/// <response code="413">
	/// Request body exceeds the global 1 MiB (<c>1,048,576</c>-byte) API hardening limit.
	/// </response>
	/// <response code="500">
	/// Unexpected internal gateway outcome status.
	/// </response>
	/// <response code="503">
	/// Simulated transient processor outage triggered by <c>ChaosSettings.GatewayFailureRatePercent</c>; no transaction is authorized and no settlement webhook is scheduled (designed to exercise Polly retries, circuit breakers, and RabbitMQ DLQ handling in <c>Payments.Worker</c>).
	/// </response>
	/// <remarks>
	/// <para><strong>Authentication:</strong> Marked <c>[AllowAnonymous]</c> as an internal simulated external processor invoked by <c>Payments.Worker</c>'s resilient <c>GatewayHttpClient</c>.</para>
	/// <para><strong>Idempotency:</strong> Stateless mock—does <em>not</em> deduplicate repeated <c>IdempotencyKey</c> values in memory; every authorized call mints a new <c>GW-*</c> transaction ID. Idempotency is enforced upstream by <c>Billing.Api</c> and webhook deduplication downstream by <c>Reconciliation.Api</c>.</para>
	/// <para><strong>Rate Limits &amp; Chaos Latency:</strong> No dedicated rate limiter beyond the global 1 MiB cap, but may intentionally sleep up to <c>15,000</c> ms based on <c>ChaosSettings.GatewayLatencyMs</c>.</para>
	/// <para><strong>Async &amp; Webhook Side Effects:</strong> On <c>200 OK</c>, schedules tracked background HTTP <c>POST</c> delivery (after <c>DeliveryDelayMs</c>, default 250 ms) of <c>X-ScholarPay-Signature</c> HMAC-SHA256-signed settlement webhooks to <c>Reconciliation.Api</c>. Under Chaos, <c>DropSettlementWebhook</c> suppresses delivery (<c>MISSING_SETTLEMENT</c>), <c>InjectDuplicateWebhook</c> sends two distinct <c>WHK-*</c>/<c>GW-*</c> webhooks (<c>DUPLICATE_CHARGE</c>), and <c>AmountDriftCents</c> mutates only the webhook's <c>SettledAmountCents</c> (<c>AMOUNT_MISMATCH</c>) while keeping <c>AuthorizedAmountCents</c> unchanged. Background tasks are best-effort drained for up to 5 seconds on host shutdown.</para>
	/// </remarks>
	[HttpPost]
	[ProducesResponseType<GatewayChargeResponse>(StatusCodes.Status200OK)]
	[ProducesResponseType(StatusCodes.Status400BadRequest)]
	[ProducesResponseType(StatusCodes.Status503ServiceUnavailable)]
	public async Task<ActionResult<GatewayChargeResponse>> AuthorizeChargeAsync(
		[FromBody] GatewayChargeRequest request,
		CancellationToken cancellationToken = default)
	{
		var result = await processorService.ProcessChargeAsync(request, cancellationToken);

		return result.Status switch
		{
			GatewayChargeOutcomeStatus.Authorized => Ok(result.Response),
			GatewayChargeOutcomeStatus.ValidationFailed => BadRequest(new { error = result.ErrorMessage }),
			GatewayChargeOutcomeStatus.SimulatedOutage => StatusCode(
				StatusCodes.Status503ServiceUnavailable,
				new { error = result.ErrorMessage }),
			_ => StatusCode(StatusCodes.Status500InternalServerError, new { error = "Unexpected gateway outcome." }),
		};
	}
}
