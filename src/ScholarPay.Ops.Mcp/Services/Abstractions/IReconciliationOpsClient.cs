using ScholarPay.Ops.Mcp.Domain;
using ScholarPay.Shared.Chaos;

namespace ScholarPay.Ops.Mcp.Services.Abstractions;

public interface IReconciliationOpsClient
{
	Task<ReconciliationSummaryDto> GetSummaryAsync(CancellationToken cancellationToken = default);

	Task<IReadOnlyList<ReconciliationExceptionDto>> GetExceptionsAsync(
		string? status = null,
		string? exceptionType = null,
		string? paymentId = null,
		CancellationToken cancellationToken = default);

	Task<ReconciliationExceptionDto?> GetExceptionByIdAsync(
		string exceptionId,
		CancellationToken cancellationToken = default);

	Task<ReconciliationSweepResultDto> RunSweepAsync(
		int? gracePeriodSeconds = null,
		CancellationToken cancellationToken = default);

	Task<ReconciliationExceptionDto> ResolveExceptionAsync(
		string exceptionId,
		string reasonCode,
		string? notes = null,
		CancellationToken cancellationToken = default);

	Task<ReconciliationExceptionDto> DismissExceptionAsync(
		string exceptionId,
		string reasonCode,
		string? notes = null,
		CancellationToken cancellationToken = default);

	Task<ReconciliationExceptionDto> ReplayExceptionAsync(
		string exceptionId,
		string reasonCode,
		string? notes = null,
		CancellationToken cancellationToken = default);

	Task<IReadOnlyList<AuditEntryDto>> GetAuditEntriesAsync(
		string? paymentId = null,
		int limit = OpsMcpConstants.DefaultQueryLimit,
		CancellationToken cancellationToken = default);

	Task<ChaosSettings> GetChaosSettingsAsync(CancellationToken cancellationToken = default);

	Task<ChaosSettings> UpdateChaosSettingsAsync(
		ChaosSettings settings,
		CancellationToken cancellationToken = default);

	Task<ChaosSettings> ResetChaosSettingsAsync(CancellationToken cancellationToken = default);
}
