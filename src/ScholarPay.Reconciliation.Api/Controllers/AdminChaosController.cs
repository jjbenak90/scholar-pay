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
