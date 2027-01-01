using System.Net;

namespace ScholarPay.Ops.Mcp.Services;

public sealed class OpsApiException(HttpStatusCode statusCode, string message) : Exception(message)
{
	public HttpStatusCode StatusCode { get; } = statusCode;
}
