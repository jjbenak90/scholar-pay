using System.Net;
using System.Net.Http.Headers;
using ScholarPay.Ops.Mcp.Services.Abstractions;

namespace ScholarPay.Ops.Mcp.Services;

public sealed class DemoTokenAuthHandler(IDemoTokenProvider tokenProvider) : DelegatingHandler
{
	protected override async Task<HttpResponseMessage> SendAsync(
		HttpRequestMessage request,
		CancellationToken cancellationToken)
	{
		var token = await tokenProvider.GetAdminTokenAsync(cancellationToken);
		request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

		var response = await base.SendAsync(request, cancellationToken);
		if (response.StatusCode != HttpStatusCode.Unauthorized)
		{
			return response;
		}

		tokenProvider.Invalidate();

		// Retry idempotent read requests once with a freshly minted token.
		if (request.Method != HttpMethod.Get || request.Content is not null)
		{
			return response;
		}

		response.Dispose();
		var refreshedToken = await tokenProvider.GetAdminTokenAsync(cancellationToken);
		request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", refreshedToken);
		return await base.SendAsync(request, cancellationToken);
	}
}
