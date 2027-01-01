namespace ScholarPay.Ops.Mcp.Services.Abstractions;

public interface IDemoTokenProvider
{
	Task<string> GetAdminTokenAsync(CancellationToken cancellationToken = default);
	void Invalidate();
}
