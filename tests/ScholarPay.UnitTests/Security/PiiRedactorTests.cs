using FluentAssertions;
using ScholarPay.Shared.Security;
using Xunit;

namespace ScholarPay.UnitTests.Security;

public sealed class PiiRedactorTests
{
	[Theory]
	[InlineData("jordan.doe@example.com", "j***@example.com")]
	[InlineData("  alice@lincoln.edu  ", "a***@lincoln.edu")]
	[InlineData("a@example.com", "***@***")]
	[InlineData("not-an-email", "***@***")]
	[InlineData("missing-domain@", "***@***")]
	[InlineData("", "[redacted]")]
	[InlineData("   ", "[redacted]")]
	[InlineData(null, "[redacted]")]
	public void MaskEmail_VariousInputs_RedactsSensitiveLocalPart(string? input, string expected)
	{
		PiiRedactor.MaskEmail(input).Should().Be(expected);
	}

	[Theory]
	[InlineData("tok_card_demo4242", "tok_****4242")]
	[InlineData("tok_ach_acct9911", "tok_****9911")]
	[InlineData("shorttok", "****")]
	[InlineData("1234", "****")]
	[InlineData("", "[none]")]
	[InlineData(null, "[none]")]
	public void MaskToken_VariousInputs_RevealsOnlyPrefixAndLastFour(string? input, string expected)
	{
		PiiRedactor.MaskToken(input).Should().Be(expected);
	}

	[Theory]
	[InlineData("Jordan Doe", "J*** D***")]
	[InlineData("  Mary   Jane   Watson ", "M*** J*** W***")]
	[InlineData("", "[redacted]")]
	[InlineData(null, "[redacted]")]
	public void MaskName_VariousInputs_PreservesInitialsOnly(string? input, string expected)
	{
		PiiRedactor.MaskName(input).Should().Be(expected);
	}

	[Theory]
	[InlineData("tok_card_demo4242")]
	[InlineData("tok_ach_bank8899")]
	[InlineData("tok_card_AbC123XyZ789")]
	public void IsSafePaymentToken_ValidTokenizedReferences_ReturnsTrue(string token)
	{
		PiiRedactor.IsSafePaymentToken(token).Should().BeTrue();
	}

	[Theory]
	[InlineData("4111111111111111")]
	[InlineData("4111-1111-1111-1111")]
	[InlineData("4111 1111 1111 1111")]
	[InlineData("378282246310005")]
	[InlineData("tok_card_4111111111111111")]
	[InlineData("tok_wire_abc12345")]
	[InlineData("tok_card_123")]
	[InlineData("")]
	[InlineData(null)]
	public void IsSafePaymentToken_RawPansOrInvalidFormats_ReturnsFalse(string? token)
	{
		PiiRedactor.IsSafePaymentToken(token).Should().BeFalse();
	}
}
