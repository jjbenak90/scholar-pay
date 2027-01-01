namespace ScholarPay.Billing.Api.Domain;

public sealed record DomainValidationResult(bool IsValid, string? ErrorMessage = null)
{
	public static DomainValidationResult Success() => new(true);
	public static DomainValidationResult Failure(string errorMessage) => new(false, errorMessage);
}
