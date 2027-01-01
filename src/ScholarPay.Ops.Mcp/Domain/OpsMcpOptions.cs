using Microsoft.Extensions.Configuration;

namespace ScholarPay.Ops.Mcp.Domain;

public static class OpsMcpConstants
{
	public const string McpHttpEndpointPath = "/mcp";
	public const string StdioArgFlag = "--stdio";

	public const int DefaultQueryLimit = 20;
	public const int MinQueryLimit = 1;
	public const int MaxQueryLimit = 50;
	public const int MinReasonCodeLength = 2;
	public const int MaxReasonCodeLength = 64;
	public const int MaxNotesLength = 500;
}

public sealed class OpsMcpOptions
{
	public const string SectionName = "OpsMcp";
	public const string DefaultBillingApiBaseUrl = "http://localhost:5001";
	public const string DefaultReconciliationApiBaseUrl = "http://localhost:5002";
	public const string DefaultGrafanaBaseUrl = "http://localhost:3000";
	public const string DefaultAspireBaseUrl = "http://localhost:18888";

	public string BillingApiBaseUrl { get; init; } = DefaultBillingApiBaseUrl;
	public string ReconciliationApiBaseUrl { get; init; } = DefaultReconciliationApiBaseUrl;
	public string GrafanaBaseUrl { get; init; } = DefaultGrafanaBaseUrl;
	public string AspireBaseUrl { get; init; } = DefaultAspireBaseUrl;
	public string? DocsRootPath { get; init; }
	public bool AllowMutatingTools { get; init; } = true;

	public static OpsMcpOptions ResolveFromConfiguration(IConfiguration configuration)
	{
		ArgumentNullException.ThrowIfNull(configuration);

		var bound = configuration.GetSection(SectionName).Get<OpsMcpOptions>() ?? new OpsMcpOptions();
		var billingEnv = configuration["BILLING_API_BASE_URL"];
		var reconEnv = configuration["RECONCILIATION_API_BASE_URL"];
		var grafanaEnv = configuration["GRAFANA_BASE_URL"];
		var aspireEnv = configuration["ASPIRE_BASE_URL"];
		var docsEnv = configuration["MCP_DOCS_ROOT"];
		var allowMutatingEnv = configuration["MCP_ALLOW_MUTATING_TOOLS"];

		var allowMutating = bound.AllowMutatingTools;
		if (!string.IsNullOrWhiteSpace(allowMutatingEnv)
			&& bool.TryParse(allowMutatingEnv.Trim(), out var parsedAllowMutating))
		{
			allowMutating = parsedAllowMutating;
		}

		return new OpsMcpOptions
		{
			BillingApiBaseUrl = NormalizeBaseUrl(billingEnv, bound.BillingApiBaseUrl, DefaultBillingApiBaseUrl),
			ReconciliationApiBaseUrl = NormalizeBaseUrl(reconEnv, bound.ReconciliationApiBaseUrl, DefaultReconciliationApiBaseUrl),
			GrafanaBaseUrl = NormalizeBaseUrl(grafanaEnv, bound.GrafanaBaseUrl, DefaultGrafanaBaseUrl),
			AspireBaseUrl = NormalizeBaseUrl(aspireEnv, bound.AspireBaseUrl, DefaultAspireBaseUrl),
			DocsRootPath = string.IsNullOrWhiteSpace(docsEnv) ? bound.DocsRootPath : docsEnv.Trim(),
			AllowMutatingTools = allowMutating,
		};
	}

	private static string NormalizeBaseUrl(string? envValue, string? boundValue, string fallback)
	{
		if (!string.IsNullOrWhiteSpace(envValue))
		{
			return envValue.Trim().TrimEnd('/');
		}

		if (!string.IsNullOrWhiteSpace(boundValue))
		{
			return boundValue.Trim().TrimEnd('/');
		}

		return fallback.TrimEnd('/');
	}
}
