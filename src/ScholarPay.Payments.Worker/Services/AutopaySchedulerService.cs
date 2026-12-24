using System.Net.Http.Headers;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ScholarPay.Shared.Security;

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

public sealed class AutopaySchedulerService(
	IHttpClientFactory httpClientFactory,
	JwtTokenService jwtTokenService,
	AutopaySchedulerOptions options,
	ILogger<AutopaySchedulerService> logger,
	TimeProvider? timeProvider = null) : BackgroundService
{
	public const string BillingClientName = "BillingAutopayClient";
	private const string AutopayRunPath = "api/autopay/run";
	private const string SchedulerUserId = "svc-autopay-worker";
	private const string SchedulerDisplayName = "Autopay Scheduler";
	private const string SchedulerEmail = "autopay-worker@scholarpay.internal";

	private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;

	protected override async Task ExecuteAsync(CancellationToken stoppingToken)
	{
		if (!options.Enabled)
		{
			AutopaySchedulerLog.SchedulerDisabled(logger);
			return;
		}

		var interval = TimeSpan.FromSeconds(Math.Max(AutopaySchedulerOptions.MinIntervalSeconds, options.IntervalSeconds));
		AutopaySchedulerLog.SchedulerStarted(logger, (int)interval.TotalSeconds);

		while (!stoppingToken.IsCancellationRequested)
		{
			try
			{
				await Task.Delay(interval, _timeProvider, stoppingToken);
				await TriggerAutopayRunAsync(stoppingToken);
			}
			catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
			{
				break;
			}
			catch (Exception ex)
			{
				AutopaySchedulerLog.ScheduledRunFailed(logger, ex);
			}
		}
	}

	private async Task TriggerAutopayRunAsync(CancellationToken cancellationToken)
	{
		var token = jwtTokenService.IssueToken(
			SchedulerUserId,
			SchedulerDisplayName,
			SchedulerEmail,
			Roles.Admin);

		var client = httpClientFactory.CreateClient(BillingClientName);
		using var request = new HttpRequestMessage(
			HttpMethod.Post,
			new Uri(AutopayRunPath, UriKind.Relative));
		request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

		using var response = await client.SendAsync(request, cancellationToken);
		AutopaySchedulerLog.ScheduledRunCompleted(logger, (int)response.StatusCode);
	}
}

internal static partial class AutopaySchedulerLog
{
	[LoggerMessage(Level = LogLevel.Information, Message = "Periodic Autopay scheduler disabled (trigger on-demand from Admin UI).")]
	public static partial void SchedulerDisabled(ILogger logger);

	[LoggerMessage(Level = LogLevel.Information, Message = "Periodic Autopay scheduler started (interval {IntervalSeconds}s).")]
	public static partial void SchedulerStarted(ILogger logger, int intervalSeconds);

	[LoggerMessage(Level = LogLevel.Information, Message = "Scheduled Autopay batch call completed with HTTP {StatusCode}.")]
	public static partial void ScheduledRunCompleted(ILogger logger, int statusCode);

	[LoggerMessage(Level = LogLevel.Warning, Message = "Scheduled Autopay batch call failed; will retry next interval.")]
	public static partial void ScheduledRunFailed(ILogger logger, Exception exception);
}
