using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ScholarPay.Reconciliation.Api.Domain;
using ScholarPay.Reconciliation.Api.Models;
using ScholarPay.Reconciliation.Api.Services;
using ScholarPay.Shared.Security;

namespace ScholarPay.Reconciliation.Api.Controllers;

[ApiController]
[Authorize(Policy = AuthPolicies.AdminOnly)]
[Route("api/reconciliation")]
public sealed class ReconciliationController(ReconciliationEngineService engineService) : ControllerBase
{
	[HttpGet("summary")]
	[ProducesResponseType<ReconciliationSummary>(StatusCodes.Status200OK)]
	public async Task<ActionResult<ReconciliationSummary>> GetSummaryAsync(
		CancellationToken cancellationToken = default)
	{
		var summary = await engineService.GetSummaryAsync(cancellationToken);
		return Ok(summary);
	}

	[HttpGet("exceptions")]
	[ProducesResponseType<IReadOnlyList<ReconciliationExceptionRecord>>(StatusCodes.Status200OK)]
	public async Task<ActionResult<IReadOnlyList<ReconciliationExceptionRecord>>> GetExceptionsAsync(
		[FromQuery] string? status = null,
		[FromQuery] string? exceptionType = null,
		[FromQuery] string? paymentId = null,
		CancellationToken cancellationToken = default)
	{
		var exceptions = await engineService.GetExceptionsAsync(
			status,
			exceptionType,
			paymentId,
			cancellationToken);

		return Ok(exceptions);
	}

	[HttpGet("exceptions/{exceptionId}")]
	[ProducesResponseType<ReconciliationExceptionRecord>(StatusCodes.Status200OK)]
	[ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
	public async Task<ActionResult<ReconciliationExceptionRecord>> GetExceptionByIdAsync(
		string exceptionId,
		CancellationToken cancellationToken = default)
	{
		var exception = await engineService.GetExceptionByIdAsync(exceptionId, cancellationToken);
		if (exception is null)
		{
			return Problem(
				title: "Reconciliation exception not found",
				detail: $"Reconciliation exception '{exceptionId}' was not found.",
				statusCode: StatusCodes.Status404NotFound);
		}

		return Ok(exception);
	}

	[HttpPost("sweep")]
	[ProducesResponseType<ReconciliationSweepResponse>(StatusCodes.Status200OK)]
	[ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
	public async Task<ActionResult<ReconciliationSweepResponse>> RunSweepAsync(
		[FromBody] ReconciliationSweepRequest? request = null,
		CancellationToken cancellationToken = default)
	{
		if (request?.GracePeriodSeconds is < 0)
		{
			return Problem(
				title: "Invalid sweep parameters",
				detail: "GracePeriodSeconds must be zero or greater.",
				statusCode: StatusCodes.Status400BadRequest);
		}

		TimeSpan? graceOverride = request?.GracePeriodSeconds is int seconds
			? TimeSpan.FromSeconds(seconds)
			: null;

		var response = await engineService.RunSweepAsync(
			ResolveActor(),
			graceOverride,
			cancellationToken);

		return Ok(response);
	}

	[HttpPost("exceptions/{exceptionId}/resolve")]
	[ProducesResponseType<ReconciliationExceptionRecord>(StatusCodes.Status200OK)]
	[ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
	[ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
	[ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
	public async Task<ActionResult<ReconciliationExceptionRecord>> ResolveExceptionAsync(
		string exceptionId,
		[FromBody] TriageActionRequest request,
		CancellationToken cancellationToken = default)
	{
		var result = await engineService.ResolveOrDismissExceptionAsync(
			exceptionId,
			ReconciliationExceptionStatuses.Resolved,
			ResolveActor(),
			request.ReasonCode,
			request.Notes,
			cancellationToken);

		return MapTriageResult(result, successStatusCode: StatusCodes.Status200OK);
	}

	[HttpPost("exceptions/{exceptionId}/dismiss")]
	[ProducesResponseType<ReconciliationExceptionRecord>(StatusCodes.Status200OK)]
	[ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
	[ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
	[ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
	public async Task<ActionResult<ReconciliationExceptionRecord>> DismissExceptionAsync(
		string exceptionId,
		[FromBody] TriageActionRequest request,
		CancellationToken cancellationToken = default)
	{
		var result = await engineService.ResolveOrDismissExceptionAsync(
			exceptionId,
			ReconciliationExceptionStatuses.Dismissed,
			ResolveActor(),
			request.ReasonCode,
			request.Notes,
			cancellationToken);

		return MapTriageResult(result, successStatusCode: StatusCodes.Status200OK);
	}

	[HttpPost("exceptions/{exceptionId}/replay")]
	[ProducesResponseType<ReconciliationExceptionRecord>(StatusCodes.Status202Accepted)]
	[ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
	[ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
	[ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
	public async Task<ActionResult<ReconciliationExceptionRecord>> ReplayExceptionAsync(
		string exceptionId,
		[FromBody] TriageActionRequest request,
		CancellationToken cancellationToken = default)
	{
		var result = await engineService.ReplayExceptionAsync(
			exceptionId,
			ResolveActor(),
			request.ReasonCode,
			request.Notes,
			cancellationToken);

		return MapTriageResult(result, successStatusCode: StatusCodes.Status202Accepted);
	}

	private ActionResult<ReconciliationExceptionRecord> MapTriageResult(
		TriageActionResult result,
		int successStatusCode) =>
		result.Status switch
		{
			TriageActionStatus.Succeeded when successStatusCode == StatusCodes.Status202Accepted =>
				Accepted($"/api/reconciliation/exceptions/{result.Exception!.Id}", result.Exception),

			TriageActionStatus.Succeeded =>
				Ok(result.Exception),

			TriageActionStatus.ValidationFailed => Problem(
				title: "Invalid triage request",
				detail: result.ErrorMessage,
				statusCode: StatusCodes.Status400BadRequest),

			TriageActionStatus.NotFound => Problem(
				title: "Reconciliation exception not found",
				detail: result.ErrorMessage,
				statusCode: StatusCodes.Status404NotFound),

			TriageActionStatus.InvalidTransition => Problem(
				title: "Invalid exception state transition",
				detail: result.ErrorMessage,
				statusCode: StatusCodes.Status409Conflict),

			_ => Problem(
				title: "Unexpected triage error",
				statusCode: StatusCodes.Status500InternalServerError),
		};

	private string ResolveActor() =>
		User.FindFirstValue(ClaimTypes.NameIdentifier) ?? "admin";
}
