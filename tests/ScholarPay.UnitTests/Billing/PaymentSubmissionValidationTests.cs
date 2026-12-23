using FluentAssertions;
using ScholarPay.Billing.Api.Domain;
using Xunit;

namespace ScholarPay.UnitTests.Billing;

public sealed class PaymentSubmissionValidationTests
{
	[Fact]
	public void ValidateSubmission_ValidInputs_ReturnsSuccess()
	{
		var result = PaymentSubmissionValidation.ValidateSubmission(
			idempotencyKey: "idem-key-001",
			enrollmentId: "ENR-001",
			installmentNumber: 1,
			paymentMethodToken: "tok_card_demo4242");

		result.IsValid.Should().BeTrue();
		result.ErrorMessage.Should().BeNull();
	}

	[Theory]
	[InlineData("", "ENR-001", 1, "tok_card_demo4242")]
	[InlineData("   ", "ENR-001", 1, "tok_card_demo4242")]
	[InlineData("idem-001", "", 1, "tok_card_demo4242")]
	[InlineData("idem-001", "ENR-001", 0, "tok_card_demo4242")]
	[InlineData("idem-001", "ENR-001", -1, "tok_card_demo4242")]
	[InlineData("idem-001", "ENR-001", 1, "4111111111111111")]
	[InlineData("idem-001", "ENR-001", 1, "4111-1111-1111-1111")]
	public void ValidateSubmission_InvalidOrRawPanInputs_ReturnsFailure(
		string idempotencyKey,
		string enrollmentId,
		int installmentNumber,
		string paymentMethodToken)
	{
		var result = PaymentSubmissionValidation.ValidateSubmission(
			idempotencyKey,
			enrollmentId,
			installmentNumber,
			paymentMethodToken);

		result.IsValid.Should().BeFalse();
		result.ErrorMessage.Should().NotBeNullOrWhiteSpace();
	}

	[Fact]
	public void ValidateSubmission_OverlongIdempotencyKey_ReturnsFailure()
	{
		var overlongKey = new string('k', PaymentSubmissionValidation.MaxIdempotencyKeyLength + 1);

		var result = PaymentSubmissionValidation.ValidateSubmission(
			overlongKey,
			"ENR-001",
			1,
			"tok_card_demo4242");

		result.IsValid.Should().BeFalse();
	}

	[Theory]
	[InlineData(InstallmentStatuses.Due, true)]
	[InlineData(InstallmentStatuses.Upcoming, true)]
	[InlineData(InstallmentStatuses.Failed, true)]
	[InlineData(InstallmentStatuses.Processing, false)]
	[InlineData(InstallmentStatuses.Paid, false)]
	public void CanSubmitInstallment_VariousStatuses_EnforcesPayableTransitions(
		string status,
		bool expectedPayable)
	{
		var installment = new Installment(
			InstallmentNumber: 1,
			DueDateUtc: new DateTimeOffset(2026, 12, 23, 0, 0, 0, TimeSpan.Zero),
			AmountCents: 84_450,
			Status: status);

		PaymentSubmissionValidation.CanSubmitInstallment(installment).Should().Be(expectedPayable);
	}
}
