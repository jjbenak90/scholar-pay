using System.Net;

namespace ScholarPay.Payments.Worker.Services;

public sealed class GatewayChargeException : Exception
{
	public HttpStatusCode StatusCode { get; }
	public string ErrorCode { get; }

	public GatewayChargeException(HttpStatusCode statusCode, string errorCode, string message)
		: base(message)
	{
		StatusCode = statusCode;
		ErrorCode = errorCode;
	}
}
