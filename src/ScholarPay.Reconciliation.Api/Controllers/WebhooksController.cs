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
