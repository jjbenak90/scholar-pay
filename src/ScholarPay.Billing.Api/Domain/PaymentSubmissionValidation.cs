using ScholarPay.Shared.Security;

namespace ScholarPay.Billing.Api.Domain;

public static class PaymentSubmissionValidation
{
	public const int MaxIdempotencyKeyLength = 128;
	private const int MinInstallmentNumber = 1;

	public static DomainValidationResult ValidateSubmission(
		string? idempotencyKey,
		string? enrollmentId,
		int installmentNumber,
		string? paymentMethodToken)
	{
		if (string.IsNullOrWhiteSpace(idempotencyKey))
		{
			return DomainValidationResult.Failure("Idempotency-Key header is required.");
		}

		if (idempotencyKey.Trim().Length > MaxIdempotencyKeyLength)
		{
			return DomainValidationResult.Failure(
				$"Idempotency-Key header cannot exceed {MaxIdempotencyKeyLength} characters.");
		}

		if (string.IsNullOrWhiteSpace(enrollmentId))
		{
			return DomainValidationResult.Failure("EnrollmentId is required.");
		}

		if (installmentNumber < MinInstallmentNumber)
		{
			return DomainValidationResult.Failure("InstallmentNumber must be at least 1.");
		}

		if (!PiiRedactor.IsSafePaymentToken(paymentMethodToken))
		{
			return DomainValidationResult.Failure(
				"PaymentMethodToken must be a safe tokenized reference (tok_card_* or tok_ach_*). Raw card or bank numbers are not permitted.");
		}

		return DomainValidationResult.Success();
	}

	public static bool CanSubmitInstallment(Installment installment)
	{
		ArgumentNullException.ThrowIfNull(installment);

		return installment.Status switch
		{
			InstallmentStatuses.Due => true,
			InstallmentStatuses.Upcoming => true,
			InstallmentStatuses.Failed => true,
			_ => false,
		};
	}
}
