using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using ScholarPay.Ops.Mcp.Domain;
using ScholarPay.Ops.Mcp.Services.Abstractions;
using ScholarPay.Shared.Chaos;

namespace ScholarPay.Ops.Mcp.Services;

public sealed class ReconciliationOpsClient(HttpClient httpClient) : IReconciliationOpsClient
{
	private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

	public Task<ReconciliationSummaryDto> GetSummaryAsync(CancellationToken cancellationToken = default) =>
		GetRequiredAsync<ReconciliationSummaryDto>("api/reconciliation/summary", cancellationToken);

	public Task<IReadOnlyList<ReconciliationExceptionDto>> GetExceptionsAsync(
		string? status = null,
		string? exceptionType = null,
		string? paymentId = null,
		CancellationToken cancellationToken = default)
	{
		var queryParts = new List<string>();
		AppendQueryParam(queryParts, "status", status);
		AppendQueryParam(queryParts, "exceptionType", exceptionType);
		AppendQueryParam(queryParts, "paymentId", paymentId);

		var path = BuildPathWithQuery("api/reconciliation/exceptions", queryParts);
		return GetRequiredListAsync<ReconciliationExceptionDto>(path, cancellationToken);
	}

	public async Task<ReconciliationExceptionDto?> GetExceptionByIdAsync(
		string exceptionId,
		CancellationToken cancellationToken = default)
	{
		var encodedId = Uri.EscapeDataString(exceptionId.Trim());
		using var response = await httpClient.GetAsync(
			new Uri($"api/reconciliation/exceptions/{encodedId}", UriKind.Relative),
			cancellationToken);

		if (response.StatusCode == HttpStatusCode.NotFound)
		{
			return null;
		}

		await OpsApiErrorParser.EnsureSuccessAsync(response, cancellationToken);
		return await response.Content.ReadFromJsonAsync<ReconciliationExceptionDto>(JsonOptions, cancellationToken);
	}

	public async Task<ReconciliationSweepResultDto> RunSweepAsync(
		int? gracePeriodSeconds = null,
		CancellationToken cancellationToken = default)
	{
		using var response = await httpClient.PostAsJsonAsync(
			new Uri("api/reconciliation/sweep", UriKind.Relative),
			new SweepPayload(gracePeriodSeconds),
			JsonOptions,
			cancellationToken);

		await OpsApiErrorParser.EnsureSuccessAsync(response, cancellationToken);
		return await ReadRequiredJsonAsync<ReconciliationSweepResultDto>(response, cancellationToken);
	}

	public Task<ReconciliationExceptionDto> ResolveExceptionAsync(
		string exceptionId,
		string reasonCode,
		string? notes = null,
		CancellationToken cancellationToken = default) =>
		PostTriageActionAsync(exceptionId, "resolve", reasonCode, notes, cancellationToken);

	public Task<ReconciliationExceptionDto> DismissExceptionAsync(
		string exceptionId,
		string reasonCode,
		string? notes = null,
		CancellationToken cancellationToken = default) =>
		PostTriageActionAsync(exceptionId, "dismiss", reasonCode, notes, cancellationToken);

	public Task<ReconciliationExceptionDto> ReplayExceptionAsync(
		string exceptionId,
		string reasonCode,
		string? notes = null,
		CancellationToken cancellationToken = default) =>
		PostTriageActionAsync(exceptionId, "replay", reasonCode, notes, cancellationToken);

	public Task<IReadOnlyList<AuditEntryDto>> GetAuditEntriesAsync(
		string? paymentId = null,
		int limit = OpsMcpConstants.DefaultQueryLimit,
		CancellationToken cancellationToken = default)
	{
		var clampedLimit = OpsMcpValidation.ClampLimit(limit);
		var queryParts = new List<string> { $"limit={clampedLimit}" };
		AppendQueryParam(queryParts, "paymentId", paymentId);

		var path = BuildPathWithQuery("api/audit", queryParts);
		return GetRequiredListAsync<AuditEntryDto>(path, cancellationToken);
	}

	public Task<ChaosSettings> GetChaosSettingsAsync(CancellationToken cancellationToken = default) =>
		GetRequiredAsync<ChaosSettings>("api/admin/chaos", cancellationToken);

	public async Task<ChaosSettings> UpdateChaosSettingsAsync(
		ChaosSettings settings,
		CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(settings);

		using var response = await httpClient.PutAsJsonAsync(
			new Uri("api/admin/chaos", UriKind.Relative),
			settings,
			JsonOptions,
			cancellationToken);

		await OpsApiErrorParser.EnsureSuccessAsync(response, cancellationToken);
		return await ReadRequiredJsonAsync<ChaosSettings>(response, cancellationToken);
	}

	public async Task<ChaosSettings> ResetChaosSettingsAsync(CancellationToken cancellationToken = default)
	{
		using var response = await httpClient.PostAsync(
			new Uri("api/admin/chaos/reset", UriKind.Relative),
			content: null,
			cancellationToken);

		await OpsApiErrorParser.EnsureSuccessAsync(response, cancellationToken);
		return await ReadRequiredJsonAsync<ChaosSettings>(response, cancellationToken);
	}

	private async Task<ReconciliationExceptionDto> PostTriageActionAsync(
		string exceptionId,
		string actionSegment,
		string reasonCode,
		string? notes,
		CancellationToken cancellationToken)
	{
		var encodedId = Uri.EscapeDataString(exceptionId.Trim());
		using var response = await httpClient.PostAsJsonAsync(
			new Uri($"api/reconciliation/exceptions/{encodedId}/{actionSegment}", UriKind.Relative),
			new TriagePayload(reasonCode.Trim(), string.IsNullOrWhiteSpace(notes) ? null : notes.Trim()),
			JsonOptions,
			cancellationToken);

		await OpsApiErrorParser.EnsureSuccessAsync(response, cancellationToken);
		return await ReadRequiredJsonAsync<ReconciliationExceptionDto>(response, cancellationToken);
	}

	private async Task<T> GetRequiredAsync<T>(string relativePath, CancellationToken cancellationToken)
	{
		using var response = await httpClient.GetAsync(new Uri(relativePath, UriKind.Relative), cancellationToken);
		await OpsApiErrorParser.EnsureSuccessAsync(response, cancellationToken);
		return await ReadRequiredJsonAsync<T>(response, cancellationToken);
	}

	private async Task<IReadOnlyList<T>> GetRequiredListAsync<T>(string relativePath, CancellationToken cancellationToken)
	{
		using var response = await httpClient.GetAsync(new Uri(relativePath, UriKind.Relative), cancellationToken);
		await OpsApiErrorParser.EnsureSuccessAsync(response, cancellationToken);
		var result = await response.Content.ReadFromJsonAsync<List<T>>(JsonOptions, cancellationToken);
		return result ?? [];
	}

	private static async Task<T> ReadRequiredJsonAsync<T>(HttpResponseMessage response, CancellationToken cancellationToken)
	{
		var payload = await response.Content.ReadFromJsonAsync<T>(JsonOptions, cancellationToken);
		return payload ?? throw new OpsApiException(
			HttpStatusCode.BadGateway,
			$"Upstream API returned an empty response body for {typeof(T).Name}.");
	}

	private static void AppendQueryParam(List<string> queryParts, string name, string? value)
	{
		if (!string.IsNullOrWhiteSpace(value))
		{
			queryParts.Add($"{name}={Uri.EscapeDataString(value.Trim())}");
		}
	}

	private static string BuildPathWithQuery(string basePath, List<string> queryParts) =>
		queryParts.Count == 0
			? basePath
			: $"{basePath}?{string.Join('&', queryParts)}";

	private sealed record SweepPayload(int? GracePeriodSeconds);

	private sealed record TriagePayload(string ReasonCode, string? Notes);
}
