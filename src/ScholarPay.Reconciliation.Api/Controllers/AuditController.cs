using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ScholarPay.Reconciliation.Api.Domain;
using ScholarPay.Reconciliation.Api.Services;
using ScholarPay.Shared.Security;

namespace ScholarPay.Reconciliation.Api.Controllers;

[ApiController]
[Authorize(Policy = AuthPolicies.AdminOnly)]
[Route("api/audit")]
public sealed class AuditController(ReconciliationEngineService engineService) : ControllerBase
{
	private const int DefaultLimit = 100;

	/// <summary>
	/// Retrieves entries from the immutable, append-only reconciliation and operations audit log, optionally filtered by payment ID and sorted newest first.
	/// </summary>
	/// <param name="paymentId">
	/// Optional query parameter restricting results to audit records correlated with a single payment ID (trimmed when provided; ignored if blank).
	/// </param>
	/// <param name="limit">
	/// Maximum number of audit entries to return. Defaults to <c>100</c> and is silently clamped server-side to the inclusive range <c>1..500</c> rather than failing validation.
	/// </param>
	/// <param name="cancellationToken">
	/// Cooperative cancellation token propagated to the MongoDB read query.
	/// </param>
	/// <returns>
	/// A read-only list of immutable <see cref="AuditEntry"/> records sorted descending by <c>OccurredAtUtc</c>, each containing actor, action, target ID, mandatory reason code, UTC timestamp, and W3C <c>TraceId</c>.
	/// </returns>
	/// <response code="200">
	/// Returns up to the clamped <paramref name="limit"/> matching <see cref="AuditEntry"/> records (empty list if none exist).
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
	/// <para><strong>Authentication:</strong> Restricted to <c>AdminOnly</c> callers so families cannot inspect operational triage notes or internal trace identifiers.</para>
	/// <para><strong>Immutability Invariant:</strong> This controller exposes strictly read-only <c>GET</c> access; mutating HTTP verbs (<c>POST</c>, <c>PUT</c>, <c>PATCH</c>, <c>DELETE</c>) are intentionally absent and yield <c>405 Method Not Allowed</c> to enforce append-only compliance for <c>audit_entries</c>.</para>
	/// <para><strong>Indexing &amp; Idempotency:</strong> Safe, read-only, and idempotent. Queries are served via MongoDB <c>IXSCAN</c> indexes (<c>ix_audit_occurred_desc</c> and <c>ix_audit_payment</c>) with no database writes or broker events.</para>
	/// <para><strong>Rate Limits:</strong> No dedicated per-endpoint rate limiter is configured; result volume is bounded by the 500-record server-side cap.</para>
	/// </remarks>
	[HttpGet]
	[ProducesResponseType<IReadOnlyList<AuditEntry>>(StatusCodes.Status200OK)]
	public async Task<ActionResult<IReadOnlyList<AuditEntry>>> GetAuditEntriesAsync(
		[FromQuery] string? paymentId = null,
		[FromQuery] int limit = DefaultLimit,
		CancellationToken cancellationToken = default)
	{
		var entries = await engineService.GetAuditEntriesAsync(paymentId, limit, cancellationToken);
		return Ok(entries);
	}
}
