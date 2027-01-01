using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.Logging;
using Polly.CircuitBreaker;
using Polly.Timeout;
using ScholarPay.Payments.Worker.Services.Abstractions;
using ScholarPay.Shared.Contracts;
using ScholarPay.Shared.Observability;

namespace ScholarPay.Payments.Worker.Services;

public sealed class GatewayHttpClient(
	HttpClient httpClient,
	ScholarPayMetrics metrics,
	ILogger<GatewayHttpClient> logger) : IGatewayClient
{
	private const string ChargesEndpointPath = "api/charges";

	public async Task<GatewayChargeResponse> AuthorizeChargeAsync(
		GatewayChargeRequest request,
		CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(request);

		var startedAt = Stopwatch.GetTimestamp();

		HttpResponseMessage response;
		try
		{
			response = await httpClient.PostAsJsonAsync(
				new Uri(ChargesEndpointPath, UriKind.Relative),
				request,
				cancellationToken);
		}
		catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
		{
			var failedElapsedMs = Stopwatch.GetElapsedTime(startedAt).TotalMilliseconds;
			var outcome = ClassifyTransportException(ex);
			metrics.RecordGatewayDurationMs(failedElapsedMs, outcome);
			GatewayClientLog.GatewayChargeTransportFailed(
				logger,
				request.PaymentId,
				outcome,
				failedElapsedMs,
				ex);
			throw;
		}

		using (response)
		{
			var elapsedMs = Stopwatch.GetElapsedTime(startedAt).TotalMilliseconds;

			if (!response.IsSuccessStatusCode)
			{
				var errorCode = $"GATEWAY_{(int)response.StatusCode}";
				metrics.RecordGatewayDurationMs(elapsedMs, errorCode);
				GatewayClientLog.GatewayChargeFailed(logger, request.PaymentId, (int)response.StatusCode, elapsedMs);

				var body = await response.Content.ReadAsStringAsync(cancellationToken);
				throw new GatewayChargeException(
					response.StatusCode,
					errorCode,
					$"Gateway returned HTTP {(int)response.StatusCode} for payment {request.PaymentId}: {body}");
			}

			var chargeResponse = await response.Content.ReadFromJsonAsync<GatewayChargeResponse>(cancellationToken)
				?? throw new GatewayChargeException(
					HttpStatusCode.BadGateway,
					"GATEWAY_EMPTY_BODY",
					$"Gateway returned an empty response body for payment {request.PaymentId}.");

			metrics.RecordGatewayDurationMs(elapsedMs, "authorized");
			GatewayClientLog.GatewayChargeAuthorized(
				logger,
				request.PaymentId,
				chargeResponse.GatewayTransactionId,
				elapsedMs);

			return chargeResponse;
		}
	}

	private static string ClassifyTransportException(Exception exception) =>
		exception switch
		{
			BrokenCircuitException => "circuit_open",
			TimeoutRejectedException => "timeout",
			HttpRequestException => "network_error",
			_ => "transport_error",
		};
}

internal static partial class GatewayClientLog
{
	[LoggerMessage(
		Level = LogLevel.Information,
		Message = "Gateway authorized payment {PaymentId} as {GatewayTransactionId} in {ElapsedMs:F1}ms.")]
	public static partial void GatewayChargeAuthorized(
		ILogger logger,
		string paymentId,
		string gatewayTransactionId,
		double elapsedMs);

	[LoggerMessage(
		Level = LogLevel.Warning,
		Message = "Gateway charge failed for payment {PaymentId} with HTTP {StatusCode} after {ElapsedMs:F1}ms.")]
	public static partial void GatewayChargeFailed(
		ILogger logger,
		string paymentId,
		int statusCode,
		double elapsedMs);

	[LoggerMessage(
		Level = LogLevel.Warning,
		Message = "Gateway charge transport failed for payment {PaymentId} ({Outcome}) after {ElapsedMs:F1}ms.")]
	public static partial void GatewayChargeTransportFailed(
		ILogger logger,
		string paymentId,
		string outcome,
		double elapsedMs,
		Exception exception);
}
