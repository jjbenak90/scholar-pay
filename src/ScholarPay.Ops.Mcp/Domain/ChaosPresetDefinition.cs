using ScholarPay.Shared.Chaos;

namespace ScholarPay.Ops.Mcp.Domain;

public sealed record ChaosPresetDefinition(
	string Name,
	string Description,
	ChaosSettings Settings,
	bool IsReset = false);
