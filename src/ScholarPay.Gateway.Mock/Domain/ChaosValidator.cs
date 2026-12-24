using ScholarPay.Shared.Chaos;

namespace ScholarPay.Gateway.Mock.Domain;

public sealed record ChaosValidationResult(bool IsValid, string? ErrorMessage = null)
{
	public static ChaosValidationResult Success() => new(true);
	public static ChaosValidationResult Failure(string errorMessage) => new(false, errorMessage);
}

public static class ChaosValidator
{
	public const long MaxAbsAmountDriftCents = 100_000;

	public static ChaosValidationResult Validate(ChaosSettings? settings)
	{
		if (settings is null)
		{
			return ChaosValidationResult.Failure("Chaos settings payload is required.");
		}

		if (settings.GatewayFailureRatePercent < ChaosBounds.MinFailureRatePercent
			|| settings.GatewayFailureRatePercent > ChaosBounds.MaxFailureRatePercent)
		{
			return ChaosValidationResult.Failure(
				$"GatewayFailureRatePercent must be between {ChaosBounds.MinFailureRatePercent} and {ChaosBounds.MaxFailureRatePercent}.");
		}

		if (settings.GatewayLatencyMs < ChaosBounds.MinLatencyMs
			|| settings.GatewayLatencyMs > ChaosBounds.MaxLatencyMs)
		{
			return ChaosValidationResult.Failure(
				$"GatewayLatencyMs must be between {ChaosBounds.MinLatencyMs} and {ChaosBounds.MaxLatencyMs}.");
		}

		if (settings.AmountDriftCents < -MaxAbsAmountDriftCents
			|| settings.AmountDriftCents > MaxAbsAmountDriftCents)
		{
			return ChaosValidationResult.Failure(
				$"AmountDriftCents must be between -{MaxAbsAmountDriftCents} and {MaxAbsAmountDriftCents}.");
		}

		return ChaosValidationResult.Success();
	}
}
