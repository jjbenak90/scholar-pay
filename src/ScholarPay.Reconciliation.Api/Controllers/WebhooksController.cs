using System.Text;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ScholarPay.Reconciliation.Api.Services;
using ScholarPay.Shared.Contracts;

namespace ScholarPay.Reconciliation.Api.Controllers;

public sealed record WebhookReceiptResponse(
	string WebhookId,
	string PaymentId,
	string GatewayTransactionId,
	bool Duplicate);

[ApiController]
[AllowAnonymous]
[Route("api/webhooks")]
public sealed class WebhooksController(WebhookIngestionService ingestionService) : ControllerBase
{
	/// <summary>
	/// Ingests an HMAC-SHA256-signed external gateway settlement webhook, validates PCI and schema constraints, deduplicates by <c>WebhookId</c>, and publishes <c>SettlementReceived</c> on first receipt.
	/// </summary>
	/// <param name="signatureHeader">
	/// Required <c>X-ScholarPay-Signature</c> HTTP header formatted as <c>sha256=&lt;64 lowercase hex characters&gt;</c>, computed over the exact raw UTF-8 request body using the shared webhook secret.
	/// Verified with constant-time comparison (<see cref="System.Security.Cryptography.CryptographicOperations.FixedTimeEquals"/>) before JSON parsing or database access.
	/// </param>
	/// <param name="cancellationToken">
	/// Cooperative cancellation token propagated to raw request-body reading, MongoDB persistence, and RabbitMQ publishing.
	/// </param>
	/// <returns>
	/// A <see cref="WebhookReceiptResponse"/> identifying the ingested <c>WebhookId</c>, <c>PaymentId</c>, <c>GatewayTransactionId</c>, and whether the delivery was deduplicated (<c>Duplicate</c>).
	/// </returns>
	/// <response code="202">
	/// Signature verified, payload validated, settlement record inserted into <c>gateway_settlements</c>, and <c>SettlementReceived</c> published asynchronously to RabbitMQ (<c>Duplicate = false</c>).
	/// </response>
	/// <response code="200">
	/// Signature verified and payload valid, but a settlement with the same <c>WebhookId</c> was already ingested (MongoDB <c>_id</c> duplicate key <c>11000</c>); returns the existing receipt with <c>Duplicate = true</c> without re-publishing <c>SettlementReceived</c>.
	/// </response>
	/// <response code="400">
	/// Signature was valid, but the raw body was empty, contained a raw 16-digit payment card PAN pattern, failed JSON deserialization, missed required fields (<c>WebhookId</c>, <c>GatewayTransactionId</c>, <c>PaymentId</c>, <c>InstitutionId</c>, <c>Currency</c>, <c>Status</c>), or had <c>SettledAmountCents &lt;= 0</c>; returned as RFC 7807 <see cref="ProblemDetails"/>.
	/// </response>
	/// <response code="401">
	/// <c>X-ScholarPay-Signature</c> header is missing, malformed, computed with the wrong secret, or does not match the raw request body bytes; returned as RFC 7807 <see cref="ProblemDetails"/> prior to parsing or persistence.
	/// </response>
	/// <response code="413">
	/// Request body exceeds the global 1 MiB (<c>1,048,576</c>-byte) API hardening limit.
	/// </response>
	/// <response code="500">
	/// Unexpected ingestion state or unhandled persistence/broker error, returned as RFC 7807 <see cref="ProblemDetails"/> with a correlated <c>traceId</c>.
	/// </response>
	/// <remarks>
	/// <para><strong>Authentication:</strong> Marked <c>[AllowAnonymous]</c> for JWT bearer auth because external payment processors authenticate via <c>X-ScholarPay-Signature</c> HMAC-SHA256 instead of user JWTs. Reads <see cref="HttpRequest.Body"/> verbatim as UTF-8 so signature verification hashes the exact wire bytes.</para>
	/// <para><strong>Idempotency &amp; Duplicate Semantics:</strong> Idempotent per <c>WebhookId</c> via MongoDB's natural <c>_id</c> unique index (<c>202</c> first delivery, <c>200 Duplicate = true</c> on replays). Distinct <c>WebhookId</c> values referencing the same <c>PaymentId</c> (such as Chaos-injected duplicate settlements) are intentionally persisted so reconciliation flags <c>DUPLICATE_CHARGE</c>.</para>
	/// <para><strong>Rate Limits:</strong> No dedicated per-endpoint rate limiter beyond the global 1 MiB body limit; invalid signatures are rejected in constant time before JSON parsing or DB I/O.</para>
	/// <para><strong>Async &amp; Event Side Effects:</strong> On first acceptance (<c>202</c>), persists the raw JSON snapshot plus normalized fields (uppercase <c>Currency</c>) and publishes <c>SettlementReceived</c> to RabbitMQ. Does not synchronously run a reconciliation sweep—discrepancies (<c>AMOUNT_MISMATCH</c>, <c>DUPLICATE_CHARGE</c>, <c>ORPHAN_SETTLEMENT</c>) are materialized on <c>POST /api/reconciliation/sweep</c>.</para>
	/// </remarks>
	[HttpPost("settlement")]
	[ProducesResponseType<WebhookReceiptResponse>(StatusCodes.Status202Accepted)]
	[ProducesResponseType<WebhookReceiptResponse>(StatusCodes.Status200OK)]
	[ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
	[ProducesResponseType<ProblemDetails>(StatusCodes.Status401Unauthorized)]
	public async Task<ActionResult<WebhookReceiptResponse>> ReceiveSettlementWebhookAsync(
		[FromHeader(Name = HeaderNames.WebhookSignature)] string? signatureHeader,
		CancellationToken cancellationToken = default)
	{
		string rawBody;
		using (var reader = new StreamReader(Request.Body, Encoding.UTF8, detectEncodingFromByteOrderMarks: false, leaveOpen: true))
		{
			rawBody = await reader.ReadToEndAsync(cancellationToken);
		}

		var result = await ingestionService.IngestSettlementWebhookAsync(
			rawBody,
			signatureHeader,
			cancellationToken);

		return result.Status switch
		{
			WebhookIngestionStatus.Accepted => Accepted(new WebhookReceiptResponse(
				result.Record!.WebhookId,
				result.Record.PaymentId,
				result.Record.GatewayTransactionId,
				Duplicate: false)),

			WebhookIngestionStatus.Duplicate => Ok(new WebhookReceiptResponse(
				result.Record!.WebhookId,
				result.Record.PaymentId,
				result.Record.GatewayTransactionId,
				Duplicate: true)),

			WebhookIngestionStatus.InvalidSignature => Problem(
				title: "Invalid webhook signature",
				detail: result.ErrorMessage,
				statusCode: StatusCodes.Status401Unauthorized),

			WebhookIngestionStatus.InvalidPayload => Problem(
				title: "Invalid webhook payload",
				detail: result.ErrorMessage,
				statusCode: StatusCodes.Status400BadRequest),

			_ => Problem(
				title: "Unexpected webhook ingestion state",
				statusCode: StatusCodes.Status500InternalServerError),
		};
	}
}
