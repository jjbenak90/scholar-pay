using ScholarPay.Reconciliation.Api.Domain;

namespace ScholarPay.Reconciliation.Api.Services;

public sealed record TriageActionResult(
	TriageActionStatus Status,
	ReconciliationExceptionRecord? Exception = null,
	string? ErrorMessage = null);
