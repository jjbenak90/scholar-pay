using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http.Resilience;
using Polly;
using ScholarPay.Payments.Worker.Services.Abstractions;

namespace ScholarPay.Payments.Worker.Services;

public static class GatewayClientServiceCollectionExtensions
{
	public static IServiceCollection AddGatewayHttpClient(
		this IServiceCollection services,
		IConfiguration configuration)
	{
		ArgumentNullException.ThrowIfNull(services);
		ArgumentNullException.ThrowIfNull(configuration);

		var bound = configuration.GetSection(GatewayClientOptions.SectionName).Get<GatewayClientOptions>()
			?? new GatewayClientOptions();
		var envBaseUrl = configuration["GATEWAY_BASE_URL"];
		var baseUrl = string.IsNullOrWhiteSpace(envBaseUrl) ? bound.BaseUrl : envBaseUrl.Trim();
		var breakDurationSeconds = bound.BreakDurationSeconds > 0
			? bound.BreakDurationSeconds
			: GatewayClientOptions.CircuitBreakerBreakDurationSeconds;

		services.AddSingleton(new GatewayClientOptions
		{
			BaseUrl = baseUrl,
			BreakDurationSeconds = breakDurationSeconds,
		});

		services
			.AddHttpClient<IGatewayClient, GatewayHttpClient>(client =>
			{
				client.BaseAddress = new Uri(baseUrl, UriKind.Absolute);
			})
			.AddStandardResilienceHandler(options =>
			{
				options.Retry.MaxRetryAttempts = GatewayClientOptions.MaxRetryAttempts;
				options.Retry.BackoffType = DelayBackoffType.Exponential;
				options.Retry.UseJitter = true;
				options.Retry.Delay = TimeSpan.FromMilliseconds(GatewayClientOptions.RetryBaseDelayMs);

				options.AttemptTimeout.Timeout = TimeSpan.FromSeconds(GatewayClientOptions.AttemptTimeoutSeconds);
				options.TotalRequestTimeout.Timeout = TimeSpan.FromSeconds(GatewayClientOptions.TotalRequestTimeoutSeconds);

				options.CircuitBreaker.SamplingDuration = TimeSpan.FromSeconds(
					GatewayClientOptions.CircuitBreakerSamplingDurationSeconds);
				options.CircuitBreaker.FailureRatio = GatewayClientOptions.CircuitBreakerFailureRatio;
				options.CircuitBreaker.MinimumThroughput = GatewayClientOptions.CircuitBreakerMinimumThroughput;
				options.CircuitBreaker.BreakDuration = TimeSpan.FromSeconds(breakDurationSeconds);
			});

		return services;
	}
}
