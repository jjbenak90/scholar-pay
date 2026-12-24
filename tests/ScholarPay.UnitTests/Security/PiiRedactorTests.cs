using FluentAssertions;
using ScholarPay.Shared.Security;
using Xunit;

namespace ScholarPay.UnitTests.Security;

[Trait("Category", "Security")]
public sealed class PiiRedactorTests
{
	private const int MinValidTokenSuffixLength = 6;
	private const int MaxValidTokenSuffixLength = 32;

	[Theory]
	// Happy paths
	[InlineData("jordan.doe@example.com", "j***@example.com")]
	[InlineData("  alice@lincoln.edu  ", "a***@lincoln.edu")]
	[InlineData("jordan+tuition@sub.heartland.edu", "j***@sub.heartland.edu")]
	[InlineData("user@a.b.c.edu", "u***@a.b.c.edu")]
	[InlineData("maría@lincoln.edu", "m***@lincoln.edu")]
	[InlineData("alice@bücher.de", "a***@bücher.de")]
	[InlineData("42@school.edu", "4***@school.edu")]
	// Edge cases (exact local-part & @-position boundaries)
	[InlineData("ab@b.c", "a***@b.c")]
	[InlineData("a@b.c", "***@***")]
	[InlineData("a@example.com", "***@***")]
	[InlineData("ab@b@c.com", "a***@b@c.com")]
	[InlineData("a@b@c.com", "***@***")]
	[InlineData("@domain.com", "***@***")]
	[InlineData("missing-domain@", "***@***")]
	[InlineData("@", "***@***")]
	// Non-happy paths
	[InlineData("not-an-email", "***@***")]
	[InlineData("   ", "[redacted]")]
	[InlineData("\t\r\n", "[redacted]")]
	[InlineData("", "[redacted]")]
	[InlineData(null, "[redacted]")]
	public void MaskEmail_ExhaustiveCases_RedactsSensitiveLocalPart(string? input, string expected)
	{
		PiiRedactor.MaskEmail(input).Should().Be(expected);
	}

	[Theory]
	// Happy paths
	[InlineData("tok_card_demo4242", "tok_****4242")]
	[InlineData("  tok_ach_acct9911  ", "tok_****9911")]
	[InlineData("tok_card_AbCdEfGhIjKlMnOp1234", "tok_****1234")]
	// Edge cases (length boundaries: 8 vs 9 chars; 12 digits vs 13+ PAN)
	[InlineData("123456789", "1234****6789")]
	[InlineData("12345678", "****")]
	[InlineData("shorttok", "****")]
	[InlineData("1234", "****")]
	[InlineData("a", "****")]
	[InlineData("123456789012", "1234****9012")]
	// Non-happy / raw PAN inputs (must never leak BIN or last4)
	[InlineData("1234567890123", "[redacted]")]
	[InlineData("378282246310005", "[redacted]")]
	[InlineData("3782 822463 10005", "[redacted]")]
	[InlineData("4111111111111111", "[redacted]")]
	[InlineData("4111-1111-1111-4242", "[redacted]")]
	[InlineData("4111 1111 1111 4242", "[redacted]")]
	[InlineData("4111-1111 1111-1111-111", "[redacted]")]
	[InlineData("tok_card_4111111111111111", "[redacted]")]
	// Non-happy blank/null inputs
	[InlineData("\t\n", "[none]")]
	[InlineData("   ", "[none]")]
	[InlineData("", "[none]")]
	[InlineData(null, "[none]")]
	public void MaskToken_ExhaustiveCases_MasksSafelyAndRedactsRawPans(string? input, string expected)
	{
		var masked = PiiRedactor.MaskToken(input);

		masked.Should().Be(expected);
	}

	[Theory]
	// Happy paths
	[InlineData("Jordan Doe", "J*** D***")]
	[InlineData("  Mary   Jane   Watson ", "M*** J*** W***")]
	[InlineData("José Álvarez", "J*** Á***")]
	// Edge cases
	[InlineData("Madonna", "M***")]
	[InlineData("Mary-Jane Watson", "M*** W***")]
	[InlineData("A B", "A*** B***")]
	// Non-happy paths
	[InlineData("\t\r\n", "[redacted]")]
	[InlineData("   ", "[redacted]")]
	[InlineData("", "[redacted]")]
	[InlineData(null, "[redacted]")]
	public void MaskName_ExhaustiveCases_PreservesInitialsOnly(string? input, string expected)
	{
		PiiRedactor.MaskName(input).Should().Be(expected);
	}

	public static TheoryData<string?, bool> SafePaymentTokenCases() =>
		new()
		{
			// Happy paths
			{ "tok_card_demo4242", true },
			{ "tok_ach_bank8899", true },
			{ "tok_card_AbC123XyZ789", true },
			{ $"tok_card_{new string('a', MinValidTokenSuffixLength)}", true },
			{ $"tok_ach_{new string('Z', MaxValidTokenSuffixLength)}", true },
			{ "tok_ach_123456789012", true }, // 12 digits (1 below 13-digit PAN floor)

			// Edge cases (length, whitespace, casing, separators)
			{ $"tok_card_{new string('a', MinValidTokenSuffixLength - 1)}", false },
			{ $"tok_ach_{new string('z', MaxValidTokenSuffixLength + 1)}", false },
			{ "tok_card_1234567890123", false }, // 13 digits (PAN threshold)
			{ "tok_card_1234567890123456789", false }, // 19 digits (max PAN threshold)
			{ " tok_card_demo4242", false },
			{ "tok_card_demo4242 ", false },
			{ "tok_card_demo4242\n", false },
			{ "TOK_CARD_demo4242", false },
			{ "tok_Card_demo4242", false },
			{ "tok_ACH_demo9911", false },
			{ "tok_card_demo_4242", false },
			{ "tok_card_demo-4242", false },
			{ "tok_card_demo!234", false },

			// Non-happy / raw PANs & adversarial strings
			{ "4111111111111", false },
			{ "41111111111111", false },
			{ "378282246310005", false },
			{ "4111111111111111", false },
			{ "4111-1111-1111-1111", false },
			{ "4111 1111 1111 1111", false },
			{ "4111-1111 1111-1111-111", false },
			{ "tok_card_4111111111111111", false },
			{ "tok_wire_abc12345", false },
			{ "tok_bank_abc12345", false },
			{ "card_demo4242", false },
			{ "tok_card_abc123'; DROP TABLE--", false },
			{ "<script>alert(1)</script>", false },
			{ "   ", false },
			{ "", false },
			{ null, false },
		};

	[Theory]
	[MemberData(nameof(SafePaymentTokenCases))]
	public void IsSafePaymentToken_ExhaustiveCases_EnforcesTokenFormatAndBlocksRawPans(
		string? token,
		bool expectedSafe)
	{
		PiiRedactor.IsSafePaymentToken(token).Should().Be(expectedSafe);
	}
}
