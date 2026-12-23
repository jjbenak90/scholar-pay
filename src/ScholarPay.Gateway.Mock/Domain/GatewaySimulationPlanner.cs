using ScholarPay.Shared.Chaos;

namespace ScholarPay.Gateway.Mock.Domain;

public sealed record GatewaySimulationPlan(
	bool ShouldFailWith503,
	int DelayMs,
	bool EmitSettlementWebhook,
	int SettlementWebhookCount,
	long SettledAmountCents);

public static class GatewaySimulationPlanner
{
	public const int MinRollInclusive = 0;
	public const int MaxRollExclusive = 100;
	private const long MinSettledAmountCents = 1;
	private const int NormalWebhookCount = 1;
	private const int DuplicateWebhookCount = 2;

	public static GatewaySimulationPlan CreatePlan(
		long authorizedAmountCents,
		ChaosSettings settings,
		int randomRoll0To99)
	{
		ArgumentNullException.ThrowIfNull(settings);

		if (authorizedAmountCents <= 0)
		{
			throw new ArgumentOutOfRangeException(
				nameof(authorizedAmountCents),
				authorizedAmountCents,
				"Authorized amount must be greater than zero.");
		}

		if (randomRoll0To99 < MinRollInclusive || randomRoll0To99 >= MaxRollExclusive)
		{
			throw new ArgumentOutOfRangeException(
				nameof(randomRoll0To99),
				randomRoll0To99,
				$"Random roll must be in [{MinRollInclusive}, {MaxRollExclusive}).");
		}

		var shouldFail = randomRoll0To99 < settings.GatewayFailureRatePercent;
		if (shouldFail)
		{
			return new GatewaySimulationPlan(
				ShouldFailWith503: true,
				DelayMs: settings.GatewayLatencyMs,
				EmitSettlementWebhook: false,
				SettlementWebhookCount: 0,
				SettledAmountCents: authorizedAmountCents);
		}

		var settledAmountCents = Math.Max(
			MinSettledAmountCents,
			authorizedAmountCents + settings.AmountDriftCents);

		if (settings.DropSettlementWebhook)
		{
			return new GatewaySimulationPlan(
				ShouldFailWith503: false,
				DelayMs: settings.GatewayLatencyMs,
				EmitSettlementWebhook: false,
				SettlementWebhookCount: 0,
				SettledAmountCents: settledAmountCents);
		}

		var webhookCount = settings.InjectDuplicateWebhook
			? DuplicateWebhookCount
			: NormalWebhookCount;

		return new GatewaySimulationPlan(
			ShouldFailWith503: false,
			DelayMs: settings.GatewayLatencyMs,
			EmitSettlementWebhook: true,
			SettlementWebhookCount: webhookCount,
			SettledAmountCents: settledAmountCents);
	}
}
