using FluentAssertions;
using ScholarPay.Billing.Api.Domain;
using Xunit;

namespace ScholarPay.UnitTests.Billing;

public sealed class BillingValidationTests
{
	[Fact]
	public void ValidateCreatePlan_ValidInputs_ReturnsSuccess()
	{
		var result = BillingValidation.ValidateCreatePlan(
			institutionId: "INST-K12-LINCOLN",
			name: "Spring 6-Month Plan",
			totalTuitionCents: 600_000,
			enrollmentFeeCents: 2_500,
			installmentCount: 6);

		result.IsValid.Should().BeTrue();
		result.ErrorMessage.Should().BeNull();
	}

	[Theory]
	[InlineData("", "Valid Plan", 100_000, 0, 4)]
	[InlineData("INST-1", "", 100_000, 0, 4)]
	[InlineData("INST-1", "Valid Plan", 0, 0, 4)]
	[InlineData("INST-1", "Valid Plan", 100_000, -1, 4)]
	[InlineData("INST-1", "Valid Plan", 100_000, 0, 0)]
	[InlineData("INST-1", "Valid Plan", 100_000, 0, 25)]
	public void ValidateCreatePlan_InvalidInputs_ReturnsFailure(
		string institutionId,
		string name,
		long totalTuitionCents,
		long enrollmentFeeCents,
		int installmentCount)
	{
		var result = BillingValidation.ValidateCreatePlan(
			institutionId,
			name,
			totalTuitionCents,
			enrollmentFeeCents,
			installmentCount);

		result.IsValid.Should().BeFalse();
		result.ErrorMessage.Should().NotBeNullOrWhiteSpace();
	}

	[Theory]
	[InlineData(PaymentMethodTypes.Card, "Visa", "tok_card_demo4242", "4242")]
	[InlineData(PaymentMethodTypes.Ach, "Heartland Checking", "tok_ach_acct9911", "9911")]
	public void ValidatePaymentMethod_ValidTokenizedMethod_ReturnsSuccess(
		string methodType,
		string brand,
		string token,
		string last4)
	{
		var result = BillingValidation.ValidatePaymentMethod(methodType, brand, token, last4);

		result.IsValid.Should().BeTrue();
		result.ErrorMessage.Should().BeNull();
	}

	[Theory]
	[InlineData("Wire", "Bank", "tok_ach_acct9911", "9911")]
	[InlineData(PaymentMethodTypes.Card, "", "tok_card_demo4242", "4242")]
	[InlineData(PaymentMethodTypes.Card, "Visa", "4111111111111111", "1111")]
	[InlineData(PaymentMethodTypes.Card, "Visa", "4111-1111-1111-1111", "1111")]
	[InlineData(PaymentMethodTypes.Card, "Visa", "tok_card_demo4242", "42")]
	[InlineData(PaymentMethodTypes.Card, "Visa", "tok_card_demo4242", "abcd")]
	public void ValidatePaymentMethod_RawPanOrInvalidFields_ReturnsFailure(
		string methodType,
		string brand,
		string token,
		string last4)
	{
		var result = BillingValidation.ValidatePaymentMethod(methodType, brand, token, last4);

		result.IsValid.Should().BeFalse();
		result.ErrorMessage.Should().NotBeNullOrWhiteSpace();
	}
}
