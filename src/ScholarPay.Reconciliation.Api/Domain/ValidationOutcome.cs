namespace ScholarPay.Reconciliation.Api.Domain;

public sealed record ValidationOutcome(bool IsValid, string? ErrorMessage = null)
{
	public static ValidationOutcome Valid { get; } = new(true);
	public static ValidationOutcome Invalid(string errorMessage) => new(false, errorMessage);
}
