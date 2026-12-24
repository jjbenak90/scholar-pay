using ScholarPay.Shared.Security;

namespace ScholarPay.Billing.Api.Domain;

public sealed record DomainValidationResult(bool IsValid, string? ErrorMessage = null)
{
	public static DomainValidationResult Success() => new(true);
	public static DomainValidationResult Failure(string errorMessage) => new(false, errorMessage);
}

public static class BillingValidation
{
	private const int RequiredLast4Length = 4;
	private const string CardTokenPrefix = "tok_card_";
	private const string AchTokenPrefix = "tok_ach_";

	public static DomainValidationResult ValidateCreatePlan(
		string? institutionId,
		string? name,
		long totalTuitionCents,
		long enrollmentFeeCents,
		int installmentCount)
	{
		if (string.IsNullOrWhiteSpace(institutionId))
		{
			return DomainValidationResult.Failure("InstitutionId is required.");
		}

		if (string.IsNullOrWhiteSpace(name))
		{
			return DomainValidationResult.Failure("Plan name is required.");
		}

		if (totalTuitionCents <= 0)
		{
			return DomainValidationResult.Failure("TotalTuitionCents must be greater than zero.");
		}

		if (enrollmentFeeCents < 0)
		{
			return DomainValidationResult.Failure("EnrollmentFeeCents cannot be negative.");
		}

		if (installmentCount < InstallmentScheduleCalculator.MinInstallmentCount
			|| installmentCount > InstallmentScheduleCalculator.MaxInstallmentCount)
		{
			return DomainValidationResult.Failure(
				$"InstallmentCount must be between {InstallmentScheduleCalculator.MinInstallmentCount} and {InstallmentScheduleCalculator.MaxInstallmentCount}.");
		}

		if (totalTuitionCents > long.MaxValue - enrollmentFeeCents)
		{
			return DomainValidationResult.Failure("Total plan amount exceeds supported integer-cent limits.");
		}

		if (totalTuitionCents + enrollmentFeeCents < installmentCount)
		{
			return DomainValidationResult.Failure(
				"Total plan amount in cents must be at least InstallmentCount so every installment is at least 1 cent.");
		}

		return DomainValidationResult.Success();
	}

	public static DomainValidationResult ValidatePaymentMethod(
		string? methodType,
		string? brand,
		string? token,
		string? last4)
	{
		if (!string.Equals(methodType, PaymentMethodTypes.Card, StringComparison.Ordinal)
			&& !string.Equals(methodType, PaymentMethodTypes.Ach, StringComparison.Ordinal))
		{
			return DomainValidationResult.Failure(
				$"MethodType must be '{PaymentMethodTypes.Card}' or '{PaymentMethodTypes.Ach}'.");
		}

		if (string.IsNullOrWhiteSpace(brand))
		{
			return DomainValidationResult.Failure("Brand is required.");
		}

		if (!PiiRedactor.IsSafePaymentToken(token))
		{
			return DomainValidationResult.Failure(
				"Payment method token must be a safe tokenized reference (tok_card_* or tok_ach_*). Raw card or bank numbers are not permitted.");
		}

		var requiredPrefix = string.Equals(methodType, PaymentMethodTypes.Card, StringComparison.Ordinal)
			? CardTokenPrefix
			: AchTokenPrefix;

		if (!token!.StartsWith(requiredPrefix, StringComparison.Ordinal))
		{
			return DomainValidationResult.Failure(
				$"MethodType '{methodType}' requires a token starting with '{requiredPrefix}'.");
		}

		if (string.IsNullOrWhiteSpace(last4)
			|| last4.Length != RequiredLast4Length
			|| !last4.All(char.IsAsciiDigit))
		{
			return DomainValidationResult.Failure("Last4 must be exactly four numeric digits.");
		}

		return DomainValidationResult.Success();
	}
}
