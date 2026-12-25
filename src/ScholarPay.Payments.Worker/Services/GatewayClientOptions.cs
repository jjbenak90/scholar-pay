namespace ScholarPay.Payments.Worker.Services;

public sealed class GatewayClientOptions
{
	public const string SectionName = "Gateway";
	public const string DefaultBaseUrl = "http://localhost:5003";

	public const int MaxRetryAttempts = 3;
	public const int RetryBaseDelayMs = 200;
	public const int AttemptTimeoutSeconds = 5;
	public const int TotalRequestTimeoutSeconds = 20;
	public const int CircuitBreakerSamplingDurationSeconds = 30;
	public const double CircuitBreakerFailureRatio = 0.5;
	public const int CircuitBreakerMinimumThroughput = 5;
	public const int CircuitBreakerBreakDurationSeconds = 15;

	public string BaseUrl { get; init; } = DefaultBaseUrl;
	public int BreakDurationSeconds { get; init; } = CircuitBreakerBreakDurationSeconds;
}
