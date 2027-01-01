namespace ScholarPay.Ops.Mcp.Domain;

public static class TraceLinkBuilder
{
	public static TraceLinks Build(string? traceId, OpsMcpOptions options)
	{
		ArgumentNullException.ThrowIfNull(options);

		var normalizedTraceId = string.IsNullOrWhiteSpace(traceId) ? string.Empty : traceId.Trim();
		var encodedTrace = Uri.EscapeDataString(normalizedTraceId);
		var grafanaUrl = string.IsNullOrEmpty(normalizedTraceId)
			? $"{options.GrafanaBaseUrl}/explore"
			: $"{options.GrafanaBaseUrl}/explore?orgId=1&left=%5B%22now-1h%22,%22now%22,%22tempo%22,%7B%22query%22:%22{encodedTrace}%22%7D%5D";
		var aspireUrl = string.IsNullOrEmpty(normalizedTraceId)
			? $"{options.AspireBaseUrl}/traces"
			: $"{options.AspireBaseUrl}/traces/detail/{encodedTrace}";

		return new TraceLinks(normalizedTraceId, grafanaUrl, aspireUrl);
	}
}
