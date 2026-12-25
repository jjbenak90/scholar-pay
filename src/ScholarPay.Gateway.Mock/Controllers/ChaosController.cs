using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ScholarPay.Gateway.Mock.Domain;
using ScholarPay.Gateway.Mock.Services;
using ScholarPay.Shared.Chaos;

namespace ScholarPay.Gateway.Mock.Controllers;

[ApiController]
[AllowAnonymous]
[Route("api/chaos")]
public sealed class ChaosController(ChaosConfigStore chaosStore) : ControllerBase
{
	/// <summary>
	/// Returns the currently active in-memory Chaos Simulator configuration governing simulated gateway faults and webhook anomalies.
	/// </summary>
	/// <returns>
	/// The current <see cref="ChaosSettings"/> snapshot (503 failure rate, artificial latency, duplicate/dropped webhook toggles, integer-cent drift, and last update metadata).
	/// </returns>
	/// <response code="200">
	/// Returns the current thread-safe <see cref="ChaosSettings"/> snapshot.
	/// </response>
	/// <remarks>
	/// <para><strong>Authentication:</strong> Marked <c>[AllowAnonymous]</c> because <c>Gateway.Mock</c> is an internal simulated processor called by <c>Reconciliation.Api</c>'s <c>AdminOnly</c> proxy (<c>GET /api/admin/chaos</c>) and local demo tools; do not expose publicly in production.</para>
	/// <para><strong>Idempotency &amp; State:</strong> Safe, read-only, and idempotent. Reads an immutable snapshot via <see cref="System.Threading.Volatile.Read{T}(ref readonly T)"/> with zero database or broker I/O.</para>
	/// <para><strong>Rate Limits:</strong> No dedicated per-endpoint rate limiter is configured.</para>
	/// </remarks>
	[HttpGet]
	[ProducesResponseType<ChaosSettings>(StatusCodes.Status200OK)]
	public ActionResult<ChaosSettings> GetChaosSettings() =>
		Ok(chaosStore.GetCurrent());

	/// <summary>
	/// Replaces the live in-memory Chaos Simulator settings, immediately affecting all subsequent simulated gateway charge and settlement webhook calls.
	/// </summary>
	/// <param name="settings">
	/// Full <see cref="ChaosSettings"/> payload validated by <see cref="ChaosValidator.Validate"/>:
	/// <c>GatewayFailureRatePercent</c> in <c>0..100</c>, <c>GatewayLatencyMs</c> in <c>0..15000</c>, <c>AmountDriftCents</c> in <c>-100000..100000</c>, boolean <c>InjectDuplicateWebhook</c>/<c>DropSettlementWebhook</c> flags, and optional <c>UpdatedBy</c> (trimmed; defaults to <c>admin</c> if blank).
	/// </param>
	/// <returns>
	/// The newly active <see cref="ChaosSettings"/> snapshot stamped with the current UTC <c>UpdatedAtUtc</c> timestamp and resolved <c>UpdatedBy</c> actor.
	/// </returns>
	/// <response code="200">
	/// Settings validated and atomically swapped in memory; returns the updated <see cref="ChaosSettings"/> snapshot.
	/// </response>
	/// <response code="400">
	/// Payload is null or violates <see cref="ChaosValidator"/> bounds (failure rate outside <c>0..100</c>, latency outside <c>0..15000</c> ms, or amount drift outside <c>-100000..100000</c> cents).
	/// </response>
	/// <response code="413">
	/// Request body exceeds the global 1 MiB (<c>1,048,576</c>-byte) API hardening limit.
	/// </response>
	/// <remarks>
	/// <para><strong>Authentication:</strong> Marked <c>[AllowAnonymous]</c> for internal service-to-service access from <c>Reconciliation.Api</c>'s <c>AdminOnly</c> <c>PUT /api/admin/chaos</c> proxy (which appends an immutable <c>AuditEntry</c>); calling this endpoint directly bypasses RBAC and audit logging.</para>
	/// <para><strong>Idempotency &amp; Concurrency:</strong> Idempotent for identical chaos parameters (each call refreshes <c>UpdatedAtUtc</c>) and atomically published across threads via <see cref="System.Threading.Volatile.Write{T}(ref T, T)"/>. State is strictly in-memory and resets to defaults on process restart.</para>
	/// <para><strong>Rate Limits &amp; Downstream Effects:</strong> No per-endpoint rate limiter beyond the global 1 MiB cap. Changes take effect immediately for in-flight and subsequent <c>POST /api/charges</c> requests—potentially triggering Polly retries, circuit breakers, RabbitMQ DLQ faults, or reconciliation exceptions—and emit a structured <c>Information</c> log.</para>
	/// </remarks>
	[HttpPut]
	[ProducesResponseType<ChaosSettings>(StatusCodes.Status200OK)]
	[ProducesResponseType(StatusCodes.Status400BadRequest)]
	public ActionResult<ChaosSettings> UpdateChaosSettings([FromBody] ChaosSettings settings)
	{
		var validation = ChaosValidator.Validate(settings);
		if (!validation.IsValid)
		{
			return BadRequest(new { error = validation.ErrorMessage });
		}

		var updated = chaosStore.Update(settings, settings.UpdatedBy);
		return Ok(updated);
	}

	/// <summary>
	/// Resets all Chaos Simulator settings to clean defaults (0% failure rate, 0 ms latency, no webhook duplication/drops, and 0-cent drift).
	/// </summary>
	/// <returns>
	/// The reset default <see cref="ChaosSettings"/> snapshot stamped with <c>UpdatedBy = admin</c> and the current UTC timestamp.
	/// </returns>
	/// <response code="200">
	/// Chaos settings atomically restored to clean defaults and returned.
	/// </response>
	/// <remarks>
	/// <para><strong>Authentication:</strong> Marked <c>[AllowAnonymous]</c> for internal access from <c>Reconciliation.Api</c>'s <c>AdminOnly</c> <c>POST /api/admin/chaos/reset</c> proxy; direct calls do not record an audit entry.</para>
	/// <para><strong>Idempotency &amp; Side Effects:</strong> Idempotent (only <c>UpdatedAtUtc</c> advances on repeated resets). Atomically swaps the in-memory store via <c>Volatile.Write</c>, emits a structured <c>Information</c> log, and immediately restores normal gateway authorization and HMAC settlement webhook delivery for subsequent charges (existing open circuit breakers in <c>Payments.Worker</c> still observe their configured break duration).</para>
	/// <para><strong>Rate Limits:</strong> No dedicated per-endpoint rate limiter is configured.</para>
	/// </remarks>
	[HttpPost("reset")]
	[ProducesResponseType<ChaosSettings>(StatusCodes.Status200OK)]
	public ActionResult<ChaosSettings> ResetChaosSettings() =>
		Ok(chaosStore.Reset("admin"));
}
