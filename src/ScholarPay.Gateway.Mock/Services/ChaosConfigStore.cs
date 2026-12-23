using Microsoft.Extensions.Logging;
using ScholarPay.Gateway.Mock.Domain;
using ScholarPay.Shared.Chaos;

namespace ScholarPay.Gateway.Mock.Services;

public sealed class ChaosConfigStore(ILogger<ChaosConfigStore> logger)
{
	private ChaosSettings _current = new();

	public ChaosSettings GetCurrent() => Volatile.Read(ref _current);

	public ChaosSettings Update(ChaosSettings incoming, string? updatedBy = null)
	{
		var validation = ChaosValidator.Validate(incoming);
		if (!validation.IsValid)
		{
			throw new ArgumentException(validation.ErrorMessage, nameof(incoming));
		}

		var actor = ResolveActor(updatedBy, incoming.UpdatedBy);

		var updated = incoming with
		{
			UpdatedAtUtc = DateTimeOffset.UtcNow,
			UpdatedBy = actor,
		};

		Volatile.Write(ref _current, updated);

		ChaosStoreLog.ChaosSettingsUpdated(
			logger,
			updated.GatewayFailureRatePercent,
			updated.GatewayLatencyMs,
			updated.InjectDuplicateWebhook,
			updated.DropSettlementWebhook,
			updated.AmountDriftCents,
			updated.UpdatedBy);

		return updated;
	}

	public ChaosSettings Reset(string? updatedBy = null) =>
		Update(new ChaosSettings(), updatedBy ?? "system");

	private static string ResolveActor(string? updatedBy, string? incomingUpdatedBy)
	{
		if (!string.IsNullOrWhiteSpace(updatedBy))
		{
			return updatedBy.Trim();
		}

		if (!string.IsNullOrWhiteSpace(incomingUpdatedBy))
		{
			return incomingUpdatedBy.Trim();
		}

		return "admin";
	}
}

internal static partial class ChaosStoreLog
{
	[LoggerMessage(
		Level = LogLevel.Information,
		Message = "Updated chaos settings: 503Rate={FailureRatePercent}%, Latency={LatencyMs}ms, DuplicateWebhook={DuplicateWebhook}, DropSettlement={DropSettlement}, DriftCents={AmountDriftCents} by {UpdatedBy}.")]
	public static partial void ChaosSettingsUpdated(
		ILogger logger,
		int failureRatePercent,
		int latencyMs,
		bool duplicateWebhook,
		bool dropSettlement,
		long amountDriftCents,
		string updatedBy);
}
