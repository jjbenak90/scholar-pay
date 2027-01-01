namespace ScholarPay.Shared.Chaos;

public sealed record ChaosSettings
{
	public int GatewayFailureRatePercent { get; init; }
	public int GatewayLatencyMs { get; init; }
	public bool InjectDuplicateWebhook { get; init; }
	public bool DropSettlementWebhook { get; init; }
	public long AmountDriftCents { get; init; }
	public DateTimeOffset UpdatedAtUtc { get; init; } = DateTimeOffset.UtcNow;
	public string UpdatedBy { get; init; } = "system";
}
