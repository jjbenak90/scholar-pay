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
	/// <summary>
	/// Computes a live reconciliation summary comparing internal ledger entries against ingested gateway settlements and open/resolved exception totals.
	/// </summary>
	/// <param name="cancellationToken">
	/// Cooperative cancellation token propagated to MongoDB read queries.
	/// </param>
	/// <returns>
	/// A <see cref="ReconciliationSummary"/> containing total ledger/settlement counts, matched count, open/resolved exception counts, integer-cent expected/settled/net-drift totals, and a breakdown of open exceptions by type.
	/// </returns>
	/// <response code="200">
	/// Returns the computed <see cref="ReconciliationSummary"/> snapshot.
	/// </response>
	/// <response code="401">
	/// Missing, expired, or invalid bearer JWT.
	/// </response>
	/// <response code="403">
	/// Authenticated caller lacks the <c>Admin</c> role required by the <c>AdminOnly</c> policy.
	/// </response>
	/// <response code="500">
	/// Unhandled persistence or infrastructure error, returned as RFC 7807 <see cref="ProblemDetails"/> with a correlated <c>traceId</c>.
	/// </response>
	/// <remarks>
	/// <para><strong>Authentication:</strong> Restricted to <c>AdminOnly</c> callers.</para>
	/// <para><strong>Idempotency &amp; Side Effects:</strong> Safe, read-only, and idempotent. Evaluates <see cref="ReconciliationMatcher.Evaluate"/> in memory using the default 5-second missing-settlement grace period without persisting new exceptions, publishing broker events, or appending audit records (use <c>POST /api/reconciliation/sweep</c> to materialize findings).</para>
	/// <para><strong>Rate Limits:</strong> No dedicated per-endpoint rate limiter is configured.</para>
	/// </remarks>
	[HttpGet("summary")]
	[ProducesResponseType<ReconciliationSummary>(StatusCodes.Status200OK)]
	public async Task<ActionResult<ReconciliationSummary>> GetSummaryAsync(
		CancellationToken cancellationToken = default)
	{
		var summary = await engineService.GetSummaryAsync(cancellationToken);
		return Ok(summary);
	}

	/// <summary>
	/// Lists persisted reconciliation exceptions, optionally filtered by status, exception type, and/or payment ID, sorted newest first.
	/// </summary>
	/// <param name="status">
	/// Optional case-sensitive status filter (trimmed when provided; e.g., <c>Open</c>, <c>Replayed</c>, <c>Resolved</c>, <c>Dismissed</c>).
	/// </param>
	/// <param name="exceptionType">
	/// Optional case-sensitive exception type filter (trimmed when provided; e.g., <c>MISSING_SETTLEMENT</c>, <c>DUPLICATE_CHARGE</c>, <c>AMOUNT_MISMATCH</c>, <c>ORPHAN_SETTLEMENT</c>, <c>DLQ_FAILURE</c>).
	/// </param>
	/// <param name="paymentId">
	/// Optional exact payment ID filter (trimmed when provided; e.g., <c>PAY-A1B2C3D4</c>).
	/// </param>
	/// <param name="cancellationToken">
	/// Cooperative cancellation token propagated to the MongoDB read query.
	/// </param>
	/// <returns>
	/// A read-only list of <see cref="ReconciliationExceptionRecord"/> documents sorted descending by <c>RaisedAtUtc</c>.
	/// </returns>
	/// <response code="200">
	/// Returns all matching exception records (empty list if none match the combined filters).
	/// </response>
	/// <response code="401">
	/// Missing, expired, or invalid bearer JWT.
	/// </response>
	/// <response code="403">
	/// Authenticated caller lacks the <c>Admin</c> role required by the <c>AdminOnly</c> policy.
	/// </response>
	/// <response code="500">
	/// Unhandled persistence or infrastructure error, returned as RFC 7807 <see cref="ProblemDetails"/> with a correlated <c>traceId</c>.
	/// </response>
	/// <remarks>
	/// <para><strong>Authentication:</strong> Restricted to <c>AdminOnly</c> callers.</para>
	/// <para><strong>Filtering &amp; Idempotency:</strong> Safe, read-only, and idempotent. Supplied query parameters are trimmed and combined with logical AND; blank values are ignored. Supported by MongoDB <c>IXSCAN</c> indexes (<c>ix_exceptions_status_raised</c>, <c>ix_exceptions_payment</c>).</para>
	/// <para><strong>Rate Limits:</strong> No dedicated per-endpoint rate limiter is configured.</para>
	/// </remarks>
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

	/// <summary>
	/// Retrieves a single reconciliation exception by ID, including side-by-side internal ledger and gateway settlement JSON snapshots for diff inspection.
	/// </summary>
	/// <param name="exceptionId">
	/// Route identifier of the target reconciliation exception (for example, <c>EXC-A1B2C3D4</c>).
	/// </param>
	/// <param name="cancellationToken">
	/// Cooperative cancellation token propagated to the MongoDB lookup.
	/// </param>
	/// <returns>
	/// The matching <see cref="ReconciliationExceptionRecord"/> including drift in integer cents, JSON snapshots, triage metadata, and <c>TraceId</c>.
	/// </returns>
	/// <response code="200">
	/// Returns the requested <see cref="ReconciliationExceptionRecord"/>.
	/// </response>
	/// <response code="401">
	/// Missing, expired, or invalid bearer JWT.
	/// </response>
	/// <response code="403">
	/// Authenticated caller lacks the <c>Admin</c> role required by the <c>AdminOnly</c> policy.
	/// </response>
	/// <response code="404">
	/// No reconciliation exception exists with the specified <paramref name="exceptionId"/>; returned as RFC 7807 <see cref="ProblemDetails"/>.
	/// </response>
	/// <response code="500">
	/// Unhandled persistence or infrastructure error, returned as RFC 7807 <see cref="ProblemDetails"/> with a correlated <c>traceId</c>.
	/// </response>
	/// <remarks>
	/// <para><strong>Authentication:</strong> Restricted to <c>AdminOnly</c> callers.</para>
	/// <para><strong>Idempotency &amp; Rate Limits:</strong> Safe, read-only, and idempotent with no database writes, broker events, or dedicated per-endpoint rate limits.</para>
	/// </remarks>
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

	/// <summary>
	/// Executes a reconciliation sweep that evaluates internal ledger entries against gateway settlements, materializes newly detected exceptions, and auto-resolves healed exceptions.
	/// </summary>
	/// <param name="request">
	/// Optional sweep configuration specifying <c>GracePeriodSeconds</c> (<c>&gt;= 0</c>).
	/// When omitted or null, defaults to <c>5</c> seconds (<see cref="ReconciliationDefaults.MissingSettlementGracePeriodSeconds"/>) to avoid flagging in-flight settlements prematurely; pass <c>0</c> for immediate detection.
	/// </param>
	/// <param name="cancellationToken">
	/// Cooperative cancellation token propagated through MongoDB reads/writes, audit inserts, and RabbitMQ event publishing.
	/// </param>
	/// <returns>
	/// A <see cref="ReconciliationSweepResponse"/> containing <c>NewlyRaisedCount</c>, <c>AutoResolvedCount</c>, and the updated <see cref="ReconciliationSummary"/>.
	/// </returns>
	/// <response code="200">
	/// Sweep completed. Returns newly raised and auto-resolved exception counts plus the refreshed summary.
	/// </response>
	/// <response code="400">
	/// <c>GracePeriodSeconds</c> is negative; returned as RFC 7807 <see cref="ProblemDetails"/> without running the sweep.
	/// </response>
	/// <response code="401">
	/// Missing, expired, or invalid bearer JWT.
	/// </response>
	/// <response code="403">
	/// Authenticated caller lacks the <c>Admin</c> role required by the <c>AdminOnly</c> policy.
	/// </response>
	/// <response code="413">
	/// Request body exceeds the global 1 MiB (<c>1,048,576</c>-byte) API hardening limit.
	/// </response>
	/// <response code="500">
	/// Unhandled persistence or broker error, returned as RFC 7807 <see cref="ProblemDetails"/> with a correlated <c>traceId</c>.
	/// </response>
	/// <remarks>
	/// <para><strong>Authentication &amp; Actor Attribution:</strong> Restricted to <c>AdminOnly</c>; resolves the actor from <see cref="ClaimTypes.NameIdentifier"/> (falling back to <c>admin</c>).</para>
	/// <para><strong>Idempotency &amp; Deduplication:</strong> Exception creation is idempotent via the unique MongoDB index <c>ux_exceptions_dedup_key</c> (<c>{ExceptionType}:{PaymentId}</c>), so repeated sweeps will not create duplicate exceptions—however, every sweep appends a new immutable <c>RECONCILIATION_SWEEP_RUN</c> audit entry.</para>
	/// <para><strong>Async, Metrics &amp; Auto-Heal Side Effects:</strong> For each newly inserted exception, increments OpenTelemetry reconciliation metrics, appends an <c>EXCEPTION_RAISED</c> audit entry, and publishes <c>ReconciliationExceptionRaised</c> to RabbitMQ. Previously <c>Open</c> or <c>Replayed</c> exceptions whose underlying payment now cleanly matches are automatically transitioned to <c>Resolved</c> with reason code <c>SWEEP_RECONCILED</c> and an <c>EXCEPTION_RESOLVED</c> audit record.</para>
	/// <para><strong>Rate Limits:</strong> No dedicated per-endpoint rate limiter beyond the global 1 MiB body limit.</para>
	/// </remarks>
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

	/// <summary>
	/// Marks an <c>Open</c> or <c>Replayed</c> reconciliation exception as <c>Resolved</c> with a mandatory audit reason code.
	/// </summary>
	/// <param name="exceptionId">
	/// Route identifier of the reconciliation exception to resolve.
	/// </param>
	/// <param name="request">
	/// Triage payload containing a mandatory <c>ReasonCode</c> (2 to 64 trimmed characters; ASCII letters, digits, underscores, and hyphens only) and optional <c>Notes</c> (up to 500 trimmed characters).
	/// </param>
	/// <param name="cancellationToken">
	/// Cooperative cancellation token propagated to MongoDB update and audit-append operations.
	/// </param>
	/// <returns>
	/// The updated <see cref="ReconciliationExceptionRecord"/> in <c>Resolved</c> status with actor, timestamp, reason code, and notes populated.
	/// </returns>
	/// <response code="200">
	/// Exception transitioned to <c>Resolved</c> and an immutable <c>EXCEPTION_RESOLVED</c> audit entry appended.
	/// </response>
	/// <response code="400">
	/// <c>ReasonCode</c> is missing, outside <c>2..64</c> chars, contains invalid characters, or <c>Notes</c> exceeds 500 characters; returned as RFC 7807 <see cref="ProblemDetails"/>.
	/// </response>
	/// <response code="401">
	/// Missing, expired, or invalid bearer JWT.
	/// </response>
	/// <response code="403">
	/// Authenticated caller lacks the <c>Admin</c> role required by the <c>AdminOnly</c> policy.
	/// </response>
	/// <response code="404">
	/// No exception exists matching <paramref name="exceptionId"/>; returned as RFC 7807 <see cref="ProblemDetails"/>.
	/// </response>
	/// <response code="409">
	/// Exception is already in a terminal status (<c>Resolved</c> or <c>Dismissed</c>) or was concurrently modified during the optimistic status-checked update.
	/// </response>
	/// <response code="413">
	/// Request body exceeds the global 1 MiB (<c>1,048,576</c>-byte) API hardening limit.
	/// </response>
	/// <response code="500">
	/// Unexpected triage state or unhandled persistence failure, returned as RFC 7807 <see cref="ProblemDetails"/> with a correlated <c>traceId</c>.
	/// </response>
	/// <remarks>
	/// <para><strong>Authentication &amp; State Machine:</strong> Requires <c>AdminOnly</c>. Permits only <c>Open -&gt; Resolved</c> and <c>Replayed -&gt; Resolved</c>, enforced atomically via MongoDB <c>FindOneAndUpdateAsync</c> filtered on both <c>Id</c> and expected prior <c>Status</c>.</para>
	/// <para><strong>Idempotency:</strong> Not replay-idempotent—repeating a resolve request against an already-resolved exception returns <c>409 Conflict</c> rather than <c>200 OK</c>.</para>
	/// <para><strong>Audit &amp; Event Side Effects:</strong> Appends an immutable <c>EXCEPTION_RESOLVED</c> record to <c>audit_entries</c> with the admin actor and W3C <c>traceId</c>. Publishes no RabbitMQ events and triggers no payment retry.</para>
	/// <para><strong>Rate Limits:</strong> No dedicated per-endpoint rate limiter beyond the global 1 MiB body cap.</para>
	/// </remarks>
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

	/// <summary>
	/// Dismisses an <c>Open</c> or <c>Replayed</c> reconciliation exception as a documented false positive or out-of-band adjustment with a mandatory audit reason code.
	/// </summary>
	/// <param name="exceptionId">
	/// Route identifier of the reconciliation exception to dismiss.
	/// </param>
	/// <param name="request">
	/// Triage payload containing a mandatory <c>ReasonCode</c> (2 to 64 trimmed characters; ASCII letters, digits, underscores, and hyphens only) and optional <c>Notes</c> (up to 500 trimmed characters).
	/// </param>
	/// <param name="cancellationToken">
	/// Cooperative cancellation token propagated to MongoDB update and audit-append operations.
	/// </param>
	/// <returns>
	/// The updated <see cref="ReconciliationExceptionRecord"/> in <c>Dismissed</c> status with actor, timestamp, reason code, and notes populated.
	/// </returns>
	/// <response code="200">
	/// Exception transitioned to <c>Dismissed</c> and an immutable <c>EXCEPTION_DISMISSED</c> audit entry appended.
	/// </response>
	/// <response code="400">
	/// <c>ReasonCode</c> is missing, outside <c>2..64</c> chars, contains invalid characters, or <c>Notes</c> exceeds 500 characters; returned as RFC 7807 <see cref="ProblemDetails"/>.
	/// </response>
	/// <response code="401">
	/// Missing, expired, or invalid bearer JWT.
	/// </response>
	/// <response code="403">
	/// Authenticated caller lacks the <c>Admin</c> role required by the <c>AdminOnly</c> policy.
	/// </response>
	/// <response code="404">
	/// No exception exists matching <paramref name="exceptionId"/>; returned as RFC 7807 <see cref="ProblemDetails"/>.
	/// </response>
	/// <response code="409">
	/// Exception is already in a terminal status (<c>Resolved</c> or <c>Dismissed</c>) or was concurrently modified during the optimistic status-checked update.
	/// </response>
	/// <response code="413">
	/// Request body exceeds the global 1 MiB (<c>1,048,576</c>-byte) API hardening limit.
	/// </response>
	/// <response code="500">
	/// Unexpected triage state or unhandled persistence failure, returned as RFC 7807 <see cref="ProblemDetails"/> with a correlated <c>traceId</c>.
	/// </response>
	/// <remarks>
	/// <para><strong>Authentication &amp; State Machine:</strong> Requires <c>AdminOnly</c>. Permits only <c>Open -&gt; Dismissed</c> and <c>Replayed -&gt; Dismissed</c> via an atomic status-guarded MongoDB update.</para>
	/// <para><strong>Idempotency:</strong> Not replay-idempotent—subsequent dismiss calls on an already-dismissed or resolved exception return <c>409 Conflict</c>.</para>
	/// <para><strong>Audit &amp; Event Side Effects:</strong> Appends an immutable <c>EXCEPTION_DISMISSED</c> entry to <c>audit_entries</c> with the admin actor and W3C <c>traceId</c>. Emits no RabbitMQ events and triggers no payment retry.</para>
	/// <para><strong>Rate Limits:</strong> No dedicated per-endpoint rate limiter beyond the global 1 MiB body cap.</para>
	/// </remarks>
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

	/// <summary>
	/// Transitions an <c>Open</c> reconciliation exception to <c>Replayed</c> and publishes a <c>PaymentReplayRequested</c> broker event to re-queue the failed payment through Billing and Payments Worker.
	/// </summary>
	/// <param name="exceptionId">
	/// Route identifier of the <c>Open</c> reconciliation exception whose payment should be replayed.
	/// </param>
	/// <param name="request">
	/// Triage payload containing a mandatory <c>ReasonCode</c> (2 to 64 trimmed characters; ASCII letters, digits, underscores, and hyphens only) and optional <c>Notes</c> (up to 500 trimmed characters).
	/// </param>
	/// <param name="cancellationToken">
	/// Cooperative cancellation token propagated to MongoDB update, audit-append, and RabbitMQ publish calls.
	/// </param>
	/// <returns>
	/// The updated <see cref="ReconciliationExceptionRecord"/> in <c>Replayed</c> status.
	/// </returns>
	/// <response code="202">
	/// Exception transitioned to <c>Replayed</c>, <c>EXCEPTION_REPLAYED</c> audit entry appended, and <c>PaymentReplayRequested</c> published asynchronously to RabbitMQ; includes a <c>Location</c> header pointing to <c>/api/reconciliation/exceptions/{exceptionId}</c>.
	/// </response>
	/// <response code="400">
	/// <c>ReasonCode</c> is missing, outside <c>2..64</c> chars, contains invalid characters, or <c>Notes</c> exceeds 500 characters; returned as RFC 7807 <see cref="ProblemDetails"/>.
	/// </response>
	/// <response code="401">
	/// Missing, expired, or invalid bearer JWT.
	/// </response>
	/// <response code="403">
	/// Authenticated caller lacks the <c>Admin</c> role required by the <c>AdminOnly</c> policy.
	/// </response>
	/// <response code="404">
	/// No exception exists matching <paramref name="exceptionId"/>; returned as RFC 7807 <see cref="ProblemDetails"/>.
	/// </response>
	/// <response code="409">
	/// Exception is not <c>Open</c> (already <c>Replayed</c>, <c>Resolved</c>, or <c>Dismissed</c>) or was concurrently modified during the optimistic status-checked update.
	/// </response>
	/// <response code="413">
	/// Request body exceeds the global 1 MiB (<c>1,048,576</c>-byte) API hardening limit.
	/// </response>
	/// <response code="500">
	/// Unexpected triage state or unhandled persistence/broker failure, returned as RFC 7807 <see cref="ProblemDetails"/> with a correlated <c>traceId</c>.
	/// </response>
	/// <remarks>
	/// <para><strong>Authentication &amp; State Machine:</strong> Requires <c>AdminOnly</c>. Permits strictly <c>Open -&gt; Replayed</c> via an atomic MongoDB status check so a single exception cannot be replayed twice concurrently.</para>
	/// <para><strong>Idempotency:</strong> Not replay-idempotent—a second replay request on an already-<c>Replayed</c> exception returns <c>409 Conflict</c> to prevent duplicate payment re-execution.</para>
	/// <para><strong>Async &amp; Cross-Service Side Effects:</strong> Appends an immutable <c>EXCEPTION_REPLAYED</c> audit entry and publishes <c>PaymentReplayRequested</c> to RabbitMQ. <c>Billing.Api</c>'s <c>PaymentReplayRequestedConsumer</c> consumes this event inside a MongoDB <c>rs0</c> transaction (skipping already-<c>Settled</c> payments), re-queues a fresh outbox <c>PaymentRequested</c> for <c>Payments.Worker</c>, and a subsequent reconciliation sweep auto-resolves the exception once the recovered settlement arrives.</para>
	/// <para><strong>Rate Limits:</strong> No dedicated per-endpoint rate limiter beyond the global 1 MiB body cap.</para>
	/// </remarks>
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
