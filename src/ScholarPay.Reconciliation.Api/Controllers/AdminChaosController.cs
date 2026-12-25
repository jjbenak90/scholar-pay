using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ScholarPay.Reconciliation.Api.Services;
using ScholarPay.Shared.Chaos;
using ScholarPay.Shared.Security;

namespace ScholarPay.Reconciliation.Api.Controllers;

[ApiController]
[Authorize(Policy = AuthPolicies.AdminOnly)]
[Route("api/admin/chaos")]
public sealed class AdminChaosController(
	IHttpClientFactory httpClientFactory,
	ReconciliationEngineService engineService) : ControllerBase
{
	public const string GatewayClientName = "GatewayChaosProxy";
	private const string ChaosEndpointPath = "api/chaos";
	private const string ChaosResetEndpointPath = "api/chaos/reset";

	/// <summary>
	/// Retrieves the live Chaos Simulator configuration by proxying <c>GET /api/chaos</c> on <c>ScholarPay.Gateway.Mock</c>.
	/// </summary>
	/// <param name="cancellationToken">
	/// Cooperative cancellation token propagated to the outbound HTTP call against <c>Gateway.Mock</c>.
	/// </param>
	/// <returns>
	/// The active <see cref="ChaosSettings"/> snapshot currently enforced by <c>Gateway.Mock</c>.
	/// </returns>
	/// <response code="200">
	/// Successfully retrieved the live <see cref="ChaosSettings"/> snapshot from <c>Gateway.Mock</c>.
	/// </response>
	/// <response code="401">
	/// Missing, expired, or invalid bearer JWT.
	/// </response>
	/// <response code="403">
	/// Authenticated caller lacks the <c>Admin</c> role required by the <c>AdminOnly</c> policy.
	/// </response>
	/// <response code="502">
	/// <c>Gateway.Mock</c> is unreachable, returned an HTTP error, or returned an empty JSON body; returned as RFC 7807 <see cref="ProblemDetails"/> with a correlated <c>traceId</c>.
	/// </response>
	/// <remarks>
	/// <para><strong>Authentication:</strong> Requires the <c>AdminOnly</c> policy so only Operations Admins can inspect Chaos settings through the authenticated edge API.</para>
	/// <para><strong>Idempotency &amp; Side Effects:</strong> Safe, read-only, and idempotent. Performs an outbound HTTP call via the named <see cref="GatewayClientName"/> client without mutating MongoDB or appending an audit entry.</para>
	/// <para><strong>Rate Limits:</strong> No dedicated per-endpoint rate limiter is configured.</para>
	/// </remarks>
	[HttpGet]
	[ProducesResponseType<ChaosSettings>(StatusCodes.Status200OK)]
	[ProducesResponseType<ProblemDetails>(StatusCodes.Status502BadGateway)]
	public async Task<ActionResult<ChaosSettings>> GetChaosSettingsAsync(
		CancellationToken cancellationToken = default)
	{
		var client = httpClientFactory.CreateClient(GatewayClientName);
		try
		{
			var settings = await client.GetFromJsonAsync<ChaosSettings>(
				new Uri(ChaosEndpointPath, UriKind.Relative),
				cancellationToken);

			return settings is null
				? Problem(
					title: "Gateway returned empty chaos configuration",
					statusCode: StatusCodes.Status502BadGateway)
				: Ok(settings);
		}
		catch (HttpRequestException)
		{
			return Problem(
				title: "Gateway chaos service unavailable",
				detail: "Could not reach Gateway.Mock to retrieve Chaos Simulator settings.",
				statusCode: StatusCodes.Status502BadGateway);
		}
	}

	/// <summary>
	/// Updates the live Chaos Simulator settings on <c>ScholarPay.Gateway.Mock</c> and records an immutable audit entry capturing the actor and new chaos parameters.
	/// </summary>
	/// <param name="incoming">
	/// Desired <see cref="ChaosSettings"/> configuration (<c>GatewayFailureRatePercent</c> in <c>0..100</c>, <c>GatewayLatencyMs</c> in <c>0..15000</c>, <c>AmountDriftCents</c> in <c>-100000..100000</c>, and webhook duplication/drop toggles).
	/// Any caller-supplied <c>UpdatedBy</c> value is overwritten with the authenticated admin's <see cref="ClaimTypes.NameIdentifier"/> (falling back to <c>admin</c>).
	/// </param>
	/// <param name="cancellationToken">
	/// Cooperative cancellation token propagated to the outbound <c>PUT /api/chaos</c> request and the subsequent MongoDB audit append.
	/// </param>
	/// <returns>
	/// The active <see cref="ChaosSettings"/> snapshot echoed back by <c>Gateway.Mock</c>.
	/// </returns>
	/// <response code="200">
	/// Chaos settings applied on <c>Gateway.Mock</c> and an immutable <c>CHAOS_CONFIG_UPDATED</c> audit entry appended to MongoDB.
	/// </response>
	/// <response code="400">
	/// <c>Gateway.Mock</c> rejected the payload as invalid (for example, out-of-range failure rate, latency, or drift); forwarded as RFC 7807 <see cref="ProblemDetails"/> without appending an audit entry.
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
	/// <response code="502">
	/// <c>Gateway.Mock</c> is unreachable, returned a non-400 failure status, or returned an empty JSON body; returned as RFC 7807 <see cref="ProblemDetails"/>.
	/// </response>
	/// <remarks>
	/// <para><strong>Authentication &amp; Actor Attribution:</strong> Requires <c>AdminOnly</c> and always stamps <c>UpdatedBy</c> from the verified JWT identity to prevent actor spoofing in audit logs.</para>
	/// <para><strong>Audit &amp; Downstream Side Effects:</strong> On upstream success, appends an immutable <c>AuditEntry</c> (<c>Action = CHAOS_CONFIG_UPDATED</c>, <c>ReasonCode = CHAOS_SIMULATOR_UPDATED</c>, trace-correlated) to <c>audit_entries</c>. Updated chaos settings immediately affect subsequent gateway charges and settlement webhooks across the cluster.</para>
	/// <para><strong>Idempotency &amp; Rate Limits:</strong> Idempotent with respect to the active gateway configuration, but each successful <c>PUT</c> appends a new immutable audit entry. No dedicated per-endpoint rate limiter beyond the global 1 MiB body limit.</para>
	/// </remarks>
	[HttpPut]
	[ProducesResponseType<ChaosSettings>(StatusCodes.Status200OK)]
	[ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
	[ProducesResponseType<ProblemDetails>(StatusCodes.Status502BadGateway)]
	public async Task<ActionResult<ChaosSettings>> UpdateChaosSettingsAsync(
		[FromBody] ChaosSettings incoming,
		CancellationToken cancellationToken = default)
	{
		var actor = ResolveActor();
		var stamped = incoming with { UpdatedBy = actor };
		var client = httpClientFactory.CreateClient(GatewayClientName);

		try
		{
			using var response = await client.PutAsJsonAsync(
				new Uri(ChaosEndpointPath, UriKind.Relative),
				stamped,
				cancellationToken);

			if (response.StatusCode == HttpStatusCode.BadRequest)
			{
				var errorBody = await response.Content.ReadAsStringAsync(cancellationToken);
				return Problem(
					title: "Invalid chaos configuration",
					detail: errorBody,
					statusCode: StatusCodes.Status400BadRequest);
			}

			if (!response.IsSuccessStatusCode)
			{
				return Problem(
					title: "Gateway rejected chaos configuration update",
					statusCode: StatusCodes.Status502BadGateway);
			}

			var updated = await response.Content.ReadFromJsonAsync<ChaosSettings>(cancellationToken);
			if (updated is null)
			{
				return Problem(
					title: "Gateway returned empty chaos configuration",
					statusCode: StatusCodes.Status502BadGateway);
			}

			await engineService.AppendChaosAuditEntryAsync(
				actor: actor,
				reasonCode: "CHAOS_SIMULATOR_UPDATED",
				notes: $"503={updated.GatewayFailureRatePercent}%, latency={updated.GatewayLatencyMs}ms, dup={updated.InjectDuplicateWebhook}, drop={updated.DropSettlementWebhook}, drift={updated.AmountDriftCents}c",
				cancellationToken: cancellationToken);

			return Ok(updated);
		}
		catch (HttpRequestException)
		{
			return Problem(
				title: "Gateway chaos service unavailable",
				detail: "Could not reach Gateway.Mock to update Chaos Simulator settings.",
				statusCode: StatusCodes.Status502BadGateway);
		}
	}

	/// <summary>
	/// Resets all Chaos Simulator toggles on <c>ScholarPay.Gateway.Mock</c> to clean defaults and records an immutable reset audit entry.
	/// </summary>
	/// <param name="cancellationToken">
	/// Cooperative cancellation token propagated to the outbound <c>POST /api/chaos/reset</c> call and subsequent MongoDB audit append.
	/// </param>
	/// <returns>
	/// The restored default <see cref="ChaosSettings"/> snapshot returned by <c>Gateway.Mock</c>.
	/// </returns>
	/// <response code="200">
	/// Chaos settings reset to defaults on <c>Gateway.Mock</c> and an immutable <c>CHAOS_CONFIG_UPDATED</c> audit entry (<c>CHAOS_SIMULATOR_RESET</c>) appended to MongoDB.
	/// </response>
	/// <response code="401">
	/// Missing, expired, or invalid bearer JWT.
	/// </response>
	/// <response code="403">
	/// Authenticated caller lacks the <c>Admin</c> role required by the <c>AdminOnly</c> policy.
	/// </response>
	/// <response code="502">
	/// <c>Gateway.Mock</c> is unreachable, returned a non-success HTTP status, or returned an empty JSON body; returned as RFC 7807 <see cref="ProblemDetails"/>.
	/// </response>
	/// <remarks>
	/// <para><strong>Authentication:</strong> Requires <c>AdminOnly</c> and attributes the audit record to the authenticated admin's <see cref="ClaimTypes.NameIdentifier"/> (defaulting to <c>admin</c>).</para>
	/// <para><strong>Audit &amp; Side Effects:</strong> Appends an immutable <c>AuditEntry</c> (<c>Action = CHAOS_CONFIG_UPDATED</c>, <c>ReasonCode = CHAOS_SIMULATOR_RESET</c>) to <c>audit_entries</c> on every successful reset. Restores normal gateway behavior for new charges while any open Polly circuit breaker in <c>Payments.Worker</c> completes its break window.</para>
	/// <para><strong>Idempotency &amp; Rate Limits:</strong> Idempotent for the resulting gateway configuration, though repeated resets each append a new audit record. No dedicated per-endpoint rate limiter is configured.</para>
	/// </remarks>
	[HttpPost("reset")]
	[ProducesResponseType<ChaosSettings>(StatusCodes.Status200OK)]
	[ProducesResponseType<ProblemDetails>(StatusCodes.Status502BadGateway)]
	public async Task<ActionResult<ChaosSettings>> ResetChaosSettingsAsync(
		CancellationToken cancellationToken = default)
	{
		var actor = ResolveActor();
		var client = httpClientFactory.CreateClient(GatewayClientName);

		try
		{
			using var response = await client.PostAsync(
				new Uri(ChaosResetEndpointPath, UriKind.Relative),
				content: null,
				cancellationToken);

			if (!response.IsSuccessStatusCode)
			{
				return Problem(
					title: "Gateway failed to reset chaos configuration",
					statusCode: StatusCodes.Status502BadGateway);
			}

			var reset = await response.Content.ReadFromJsonAsync<ChaosSettings>(cancellationToken);
			if (reset is null)
			{
				return Problem(
					title: "Gateway returned empty chaos configuration",
					statusCode: StatusCodes.Status502BadGateway);
			}

			await engineService.AppendChaosAuditEntryAsync(
				actor: actor,
				reasonCode: "CHAOS_SIMULATOR_RESET",
				notes: "Reset all Chaos Simulator toggles to defaults.",
				cancellationToken: cancellationToken);

			return Ok(reset);
		}
		catch (HttpRequestException)
		{
			return Problem(
				title: "Gateway chaos service unavailable",
				detail: "Could not reach Gateway.Mock to reset Chaos Simulator settings.",
				statusCode: StatusCodes.Status502BadGateway);
		}
	}

	private string ResolveActor() =>
		User.FindFirstValue(ClaimTypes.NameIdentifier) ?? "admin";
}
