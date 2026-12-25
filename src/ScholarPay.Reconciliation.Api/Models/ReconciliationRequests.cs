using ScholarPay.Reconciliation.Api.Domain;

namespace ScholarPay.Reconciliation.Api.Models;

public sealed record ReconciliationSweepRequest(int? GracePeriodSeconds = null);

public sealed record ReconciliationSweepResponse(
	int NewlyRaisedCount,
	int AutoResolvedCount,
	ReconciliationSummary Summary);

public sealed record TriageActionRequest(
	string ReasonCode,
	string? Notes = null);

public sealed class GatewayChaosProxyOptions
{
	public const string SectionName = "Gateway";
	public const string DefaultBaseUrl = "http://localhost:5003";

	public string BaseUrl { get; init; } = DefaultBaseUrl;
}
