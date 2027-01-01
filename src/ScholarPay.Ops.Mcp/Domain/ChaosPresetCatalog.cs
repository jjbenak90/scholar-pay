using ScholarPay.Shared.Chaos;

namespace ScholarPay.Ops.Mcp.Domain;

public sealed record ChaosPresetDefinition(
	string Name,
	string Description,
	ChaosSettings Settings,
	bool IsReset = false);

public static class ChaosPresetCatalog
{
	private const int HighFailureRatePercent = 100;
	private const int HighLatencyMs = 2500;
	private const long DefaultDriftCents = 500;

	private static readonly IReadOnlyDictionary<string, ChaosPresetDefinition> Presets =
		new Dictionary<string, ChaosPresetDefinition>(StringComparer.OrdinalIgnoreCase)
		{
			["healthy"] = new(
				Name: "healthy",
				Description: "Resets all Chaos Simulator fault injections to healthy defaults.",
				Settings: new ChaosSettings(),
				IsReset: true),
			["gateway-503"] = new(
				Name: "gateway-503",
				Description: "Injects 100% HTTP 503 gateway outages to exercise Polly retries, circuit breaker, and RabbitMQ DLQ escalation.",
				Settings: new ChaosSettings { GatewayFailureRatePercent = HighFailureRatePercent }),
			["high-latency"] = new(
				Name: "high-latency",
				Description: "Injects 2500ms artificial gateway latency to trigger elevated p95/p99 latency metrics and alerts.",
				Settings: new ChaosSettings { GatewayLatencyMs = HighLatencyMs }),
			["duplicate-webhook"] = new(
				Name: "duplicate-webhook",
				Description: "Emits a duplicate HMAC-signed settlement webhook per charge to trigger DUPLICATE_CHARGE exceptions.",
				Settings: new ChaosSettings { InjectDuplicateWebhook = true }),
			["dropped-settlement"] = new(
				Name: "dropped-settlement",
				Description: "Drops outbound settlement webhooks after charging to trigger MISSING_SETTLEMENT exceptions.",
				Settings: new ChaosSettings { DropSettlementWebhook = true }),
			["amount-drift"] = new(
				Name: "amount-drift",
				Description: "Adds +500 cents (+$5.00) settlement drift to trigger AMOUNT_MISMATCH reconciliation exceptions.",
				Settings: new ChaosSettings { AmountDriftCents = DefaultDriftCents }),
		};

	public static IReadOnlyCollection<string> AllowedNames => Presets.Keys.ToArray();

	public static bool TryGetPreset(string? name, out ChaosPresetDefinition? preset)
	{
		if (string.IsNullOrWhiteSpace(name))
		{
			preset = null;
			return false;
		}

		return Presets.TryGetValue(name.Trim(), out preset);
	}
}
