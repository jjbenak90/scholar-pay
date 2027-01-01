namespace ScholarPay.Reconciliation.Api.Models;

public sealed class GatewayChaosProxyOptions
{
	public const string SectionName = "Gateway";
	public const string DefaultBaseUrl = "http://localhost:5003";

	public string BaseUrl { get; init; } = DefaultBaseUrl;
}
