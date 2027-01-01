namespace ScholarPay.Ops.Mcp.Models;

public sealed record OpsMcpHealthResponse(
	string Status,
	string Service,
	string Transport);
