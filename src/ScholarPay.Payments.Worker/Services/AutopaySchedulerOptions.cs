namespace ScholarPay.Payments.Worker.Services;

public sealed class AutopaySchedulerOptions
{
	public const string SectionName = "Autopay";
	public const int DefaultIntervalSeconds = 300;
	public const int MinIntervalSeconds = 10;
	public const string DefaultBillingApiBaseUrl = "http://localhost:5001";

	public bool Enabled { get; init; }
	public int IntervalSeconds { get; init; } = DefaultIntervalSeconds;
	public string BillingApiBaseUrl { get; init; } = DefaultBillingApiBaseUrl;
}
