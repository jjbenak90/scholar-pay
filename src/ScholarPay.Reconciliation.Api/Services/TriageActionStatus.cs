namespace ScholarPay.Reconciliation.Api.Services;

public enum TriageActionStatus
{
	Succeeded,
	ValidationFailed,
	NotFound,
	InvalidTransition,
}
