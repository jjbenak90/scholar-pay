using ScholarPay.Shared.Contracts;

namespace ScholarPay.Payments.Worker.Services.Abstractions;

public interface IGatewayClient
{
	Task<GatewayChargeResponse> AuthorizeChargeAsync(
		GatewayChargeRequest request,
		CancellationToken cancellationToken = default);
}
