using FluentAssertions;
using ScholarPay.Billing.Api.Domain;
using Xunit;

namespace ScholarPay.UnitTests.Billing;

[Trait("Category", "Unit")]
public sealed class PaymentSubmissionValidationTests
{
	public static TheoryData<string?, string?, int, string?, bool> SubmissionValidationCases() =>
		new()
		{
			// Happy paths & exact boundaries
			{ "idem-key-001", "ENR-001", 1, "tok_card_demo4242", true },
			{ "k", "ENR-002", 24, "tok_ach_demo9911", true },
			{ new string('k', PaymentSubmissionValidation.MaxIdempotencyKeyLength), "ENR-001", 1, "tok_card_demo4242", true },
			{ $"  {new string('k', PaymentSubmissionValidation.MaxIdempotencyKeyLength)}  ", "ENR-001", 1, "tok_card_demo4242", true },

			// Non-happy: missing, blank, or overlong idempotency keys
			{ null, "ENR-001", 1, "tok_card_demo4242", false },
			{ "", "ENR-001", 1, "tok_card_demo4242", false },
			{ "   ", "ENR-001", 1, "tok_card_demo4242", false },
			{ new string('k', PaymentSubmissionValidation.MaxIdempotencyKeyLength + 1), "ENR-001", 1, "tok_card_demo4242", false },

			// Non-happy: missing/blank enrollmentId
			{ "idem-001", null, 1, "tok_card_demo4242", false },
			{ "idem-001", "", 1, "tok_card_demo4242", false },
			{ "idem-001", "   ", 1, "tok_card_demo4242", false },

			// Non-happy: invalid installmentNumber
			{ "idem-001", "ENR-001", 0, "tok_card_demo4242", false },
			{ "idem-001", "ENR-001", -1, "tok_card_demo4242", false },
			{ "idem-001", "ENR-001", int.MinValue, "tok_card_demo4242", false },

			// Non-happy: raw PANs & invalid payment tokens
			{ "idem-001", "ENR-001", 1, "4111111111111111", false },
			{ "idem-001", "ENR-001", 1, "4111-1111-1111-1111", false },
			{ "idem-001", "ENR-001", 1, "tok_card_demo4242\n", false },
			{ "idem-001", "ENR-001", 1, "tok_wire_abc12345", false },
			{ "idem-001", "ENR-001", 1, "", false },
			{ "idem-001", "ENR-001", 1, null, false },
		};

	[Theory]
	[MemberData(nameof(SubmissionValidationCases))]
	public void ValidateSubmission_ExhaustiveCases_ReturnsExpectedResult(
		string? idempotencyKey,
		string? enrollmentId,
		int installmentNumber,
		string? paymentMethodToken,
		bool expectedValid)
	{
		var result = PaymentSubmissionValidation.ValidateSubmission(
			idempotencyKey,
			enrollmentId,
			installmentNumber,
			paymentMethodToken);

		result.IsValid.Should().Be(expectedValid);
		if (expectedValid)
		{
			result.ErrorMessage.Should().BeNull();
		}
		else
		{
			result.ErrorMessage.Should().NotBeNullOrWhiteSpace();
		}
	}

	[Theory]
	// Payable states
	[InlineData(InstallmentStatuses.Due, true)]
	[InlineData(InstallmentStatuses.Upcoming, true)]
	[InlineData(InstallmentStatuses.Failed, true)]
	// Non-payable states (in-flight, terminal, unknown, wrong-case, blank)
	[InlineData(InstallmentStatuses.Processing, false)]
	[InlineData(InstallmentStatuses.Paid, false)]
	[InlineData("due", false)]
	[InlineData("Settled", false)]
	[InlineData("Cancelled", false)]
	[InlineData("", false)]
	public void CanSubmitInstallment_ExhaustiveStateMachineTable_EnforcesPayableTransitions(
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

	[Fact]
	public void CanSubmitInstallment_NullInstallment_ThrowsArgumentNullException()
	{
		var action = () => PaymentSubmissionValidation.CanSubmitInstallment(null!);

		action.Should().Throw<ArgumentNullException>();
	}
}
