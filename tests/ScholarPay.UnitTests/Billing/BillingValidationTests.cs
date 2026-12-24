using FluentAssertions;
using ScholarPay.Billing.Api.Domain;
using Xunit;

namespace ScholarPay.UnitTests.Billing;

[Trait("Category", "Unit")]
public sealed class BillingValidationTests
{
	[Theory]
	// Happy paths & exact valid boundaries
	[InlineData("INST-K12-LINCOLN", "Spring 6-Month Plan", 600_000L, 2_500L, 6, true)]
	[InlineData("INST-K12-LINCOLN", "Single Payment Plan", 1L, 0L, 1, true)]
	[InlineData("INST-HED-HEARTLAND", "24-Month Max Plan", 24L, 0L, 24, true)]
	[InlineData("INST-HED-HEARTLAND", "Fee Bridges Total To Count", 2L, 2L, 4, true)]
	[InlineData("INST-HED-HEARTLAND", "Max Safe Int64 Sum", long.MaxValue - 100L, 100L, 12, true)]
	// Non-happy: missing/blank required identifiers
	[InlineData(null, "Valid Plan", 100_000L, 0L, 4, false)]
	[InlineData("", "Valid Plan", 100_000L, 0L, 4, false)]
	[InlineData("   ", "Valid Plan", 100_000L, 0L, 4, false)]
	[InlineData("INST-1", null, 100_000L, 0L, 4, false)]
	[InlineData("INST-1", "", 100_000L, 0L, 4, false)]
	[InlineData("INST-1", "   ", 100_000L, 0L, 4, false)]
	// Non-happy: invalid tuition, negative fee, out-of-range counts
	[InlineData("INST-1", "Valid Plan", 0L, 0L, 4, false)]
	[InlineData("INST-1", "Valid Plan", -1L, 0L, 4, false)]
	[InlineData("INST-1", "Valid Plan", 100_000L, -1L, 4, false)]
	[InlineData("INST-1", "Valid Plan", 100_000L, 0L, 0, false)]
	[InlineData("INST-1", "Valid Plan", 100_000L, 0L, -2, false)]
	[InlineData("INST-1", "Valid Plan", 100_000L, 0L, 25, false)]
	// Edge/non-happy: total < installmentCount ($0.00 installment guard) & Int64 overflow guard
	[InlineData("INST-1", "Sub-Cent Split", 1L, 0L, 4, false)]
	[InlineData("INST-1", "Sub-Cent Split", 2L, 1L, 4, false)]
	[InlineData("INST-1", "Int64 Overflow", long.MaxValue, 1L, 4, false)]
	[InlineData("INST-1", "Int64 Overflow", long.MaxValue - 10L, 11L, 4, false)]
	public void ValidateCreatePlan_ExhaustiveCases_ReturnsExpectedResult(
		string? institutionId,
		string? name,
		long totalTuitionCents,
		long enrollmentFeeCents,
		int installmentCount,
		bool expectedValid)
	{
		var result = BillingValidation.ValidateCreatePlan(
			institutionId,
			name,
			totalTuitionCents,
			enrollmentFeeCents,
			installmentCount);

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
	// Happy paths
	[InlineData(PaymentMethodTypes.Card, "Visa", "tok_card_demo4242", "4242", true)]
	[InlineData(PaymentMethodTypes.Card, "Mastercard", "tok_card_abc123", "0000", true)]
	[InlineData(PaymentMethodTypes.Ach, "Heartland Checking", "tok_ach_acct9911", "9911", true)]
	[InlineData(PaymentMethodTypes.Ach, "Savings", "tok_ach_123456789012", "9012", true)]
	// Non-happy: MethodType/Token prefix mismatches (B9)
	[InlineData(PaymentMethodTypes.Card, "Visa", "tok_ach_acct9911", "9911", false)]
	[InlineData(PaymentMethodTypes.Ach, "Heartland Checking", "tok_card_demo4242", "4242", false)]
	// Non-happy: unsupported or wrong-case MethodType
	[InlineData("Wire", "Bank", "tok_ach_acct9911", "9911", false)]
	[InlineData("card", "Visa", "tok_card_demo4242", "4242", false)]
	[InlineData("ach", "Checking", "tok_ach_acct9911", "9911", false)]
	[InlineData("", "Visa", "tok_card_demo4242", "4242", false)]
	[InlineData(null, "Visa", "tok_card_demo4242", "4242", false)]
	// Non-happy: missing/blank brand
	[InlineData(PaymentMethodTypes.Card, "", "tok_card_demo4242", "4242", false)]
	[InlineData(PaymentMethodTypes.Card, "   ", "tok_card_demo4242", "4242", false)]
	[InlineData(PaymentMethodTypes.Card, null, "tok_card_demo4242", "4242", false)]
	// Non-happy: raw PANs & invalid tokens
	[InlineData(PaymentMethodTypes.Card, "Visa", "4111111111111111", "1111", false)]
	[InlineData(PaymentMethodTypes.Card, "Visa", "4111-1111-1111-1111", "1111", false)]
	[InlineData(PaymentMethodTypes.Card, "Visa", "tok_card_12345", "2345", false)]
	[InlineData(PaymentMethodTypes.Card, "Visa", "tok_card_demo4242\n", "4242", false)]
	[InlineData(PaymentMethodTypes.Card, "Visa", null, "4242", false)]
	// Non-happy & edge: invalid last4 (length, letters, non-ASCII Unicode digits)
	[InlineData(PaymentMethodTypes.Card, "Visa", "tok_card_demo4242", "42", false)]
	[InlineData(PaymentMethodTypes.Card, "Visa", "tok_card_demo4242", "424", false)]
	[InlineData(PaymentMethodTypes.Card, "Visa", "tok_card_demo4242", "42424", false)]
	[InlineData(PaymentMethodTypes.Card, "Visa", "tok_card_demo4242", "abcd", false)]
	[InlineData(PaymentMethodTypes.Card, "Visa", "tok_card_demo4242", "42a2", false)]
	[InlineData(PaymentMethodTypes.Card, "Visa", "tok_card_demo4242", "٠١٢٣", false)] // Arabic-Indic digits (non-ASCII)
	[InlineData(PaymentMethodTypes.Card, "Visa", "tok_card_demo4242", "    ", false)]
	[InlineData(PaymentMethodTypes.Card, "Visa", "tok_card_demo4242", null, false)]
	public void ValidatePaymentMethod_ExhaustiveCases_ReturnsExpectedResult(
		string? methodType,
		string? brand,
		string? token,
		string? last4,
		bool expectedValid)
	{
		var result = BillingValidation.ValidatePaymentMethod(methodType, brand, token, last4);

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
}
