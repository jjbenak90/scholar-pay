namespace ScholarPay.Gateway.Mock.Domain;

public sealed record ChaosValidationResult(bool IsValid, string? ErrorMessage = null)
{
	public static ChaosValidationResult Success() => new(true);
	public static ChaosValidationResult Failure(string errorMessage) => new(false, errorMessage);
}
