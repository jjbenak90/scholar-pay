using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using ScholarPay.Ops.Mcp.Services.Abstractions;
using ScholarPay.Shared.Security;

namespace ScholarPay.Ops.Mcp.Services;

public sealed class DemoTokenProvider(
	IHttpClientFactory httpClientFactory,
	TimeProvider timeProvider) : IDemoTokenProvider, IDisposable
{
	public const string DemoTokenClientName = "BillingDemoTokenClient";
	private const string DemoTokenEndpointPath = "api/auth/demo-token";
	private static readonly TimeSpan TokenCacheDuration = TimeSpan.FromMinutes(30);
	private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

	private readonly SemaphoreSlim _gate = new(1, 1);
	private string? _cachedToken;
	private DateTimeOffset _expiresAtUtc = DateTimeOffset.MinValue;

	public async Task<string> GetAdminTokenAsync(CancellationToken cancellationToken = default)
	{
		var now = timeProvider.GetUtcNow();
		if (!string.IsNullOrEmpty(_cachedToken) && now < _expiresAtUtc)
		{
			return _cachedToken;
		}

		await _gate.WaitAsync(cancellationToken);
		try
		{
			now = timeProvider.GetUtcNow();
			if (!string.IsNullOrEmpty(_cachedToken) && now < _expiresAtUtc)
			{
				return _cachedToken;
			}

			var client = httpClientFactory.CreateClient(DemoTokenClientName);
			using var response = await client.PostAsJsonAsync(
				new Uri(DemoTokenEndpointPath, UriKind.Relative),
				new DemoTokenPayload(Roles.Admin),
				JsonOptions,
				cancellationToken);

			if (!response.IsSuccessStatusCode)
			{
				var message = await OpsApiErrorParser.ReadErrorMessageAsync(response, cancellationToken);
				throw new OpsApiException(
					response.StatusCode,
					$"Failed to acquire Admin demo token from Billing API ({(int)response.StatusCode}): {message}");
			}

			var payload = await response.Content.ReadFromJsonAsync<DemoTokenResult>(JsonOptions, cancellationToken);
			if (payload is null || string.IsNullOrWhiteSpace(payload.Token))
			{
				throw new OpsApiException(
					HttpStatusCode.BadGateway,
					"Billing API returned an empty demo token payload.");
			}

			_cachedToken = payload.Token.Trim();
			_expiresAtUtc = timeProvider.GetUtcNow().Add(TokenCacheDuration);
			return _cachedToken;
		}
		finally
		{
			_gate.Release();
		}
	}

	public void Invalidate()
	{
		_cachedToken = null;
		_expiresAtUtc = DateTimeOffset.MinValue;
	}

	public void Dispose() => _gate.Dispose();

	private sealed record DemoTokenPayload(string Role);

	private sealed record DemoTokenResult(string Token);
}
