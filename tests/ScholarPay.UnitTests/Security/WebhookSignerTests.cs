using FluentAssertions;
using ScholarPay.Shared.Security;
using Xunit;

namespace ScholarPay.UnitTests.Security;

[Trait("Category", "Security")]
public sealed class WebhookSignerTests
{
	private const string SampleSecret = "test-webhook-secret-2026";
	private const string SamplePayload = """{"paymentId":"PAY-001","settledAmountCents":50000}""";
	private const string UnicodePayload = """{"payerName":"María Núñez","note":"Tuition — Spring 2026 €"}""";
	private const int ExpectedSignatureLength = 71;
	private const int Sha256HexLength = 64;

	[Theory]
	// Happy paths
	[InlineData(SamplePayload, SampleSecret)]
	[InlineData(UnicodePayload, SampleSecret)]
	[InlineData(SamplePayload, "unicode-secret-🔑-2026")]
	// Edge cases (empty/whitespace payload, 1-char secret, whitespace-padded secret)
	[InlineData("", SampleSecret)]
	[InlineData(" ", SampleSecret)]
	[InlineData("a", "s")]
	[InlineData(SamplePayload, " secret-with-spaces ")]
	public void ComputeSignature_ValidPayloadsAndSecrets_IsDeterministicLowercaseSha256AndVerifies(
		string payload,
		string secret)
	{
		var first = WebhookSigner.ComputeSignature(payload, secret);
		var second = WebhookSigner.ComputeSignature(payload, secret);

		first.Should().Be(second);
		first.Should().StartWith("sha256=");
		first.Should().HaveLength(ExpectedSignatureLength);
		first.Should().Be(first.ToLowerInvariant());
		first["sha256=".Length..].Should().MatchRegex("^[0-9a-f]{64}$");
		WebhookSigner.VerifySignature(payload, first, secret).Should().BeTrue();
	}

	[Theory]
	// Payload differences
	[InlineData(SamplePayload, SampleSecret, """{"paymentId":"PAY-001","settledAmountCents":50001}""", SampleSecret)]
	[InlineData("a", SampleSecret, "A", SampleSecret)]
	[InlineData("", SampleSecret, " ", SampleSecret)]
	[InlineData(SamplePayload, SampleSecret, SamplePayload + " ", SampleSecret)]
	// Secret differences
	[InlineData(SamplePayload, "secret", SamplePayload, "Secret")]
	[InlineData(SamplePayload, "secret", SamplePayload, "secret ")]
	public void ComputeSignature_DistinctPayloadOrSecret_ProducesDistinctSignatures(
		string firstPayload,
		string firstSecret,
		string secondPayload,
		string secondSecret)
	{
		var first = WebhookSigner.ComputeSignature(firstPayload, firstSecret);
		var second = WebhookSigner.ComputeSignature(secondPayload, secondSecret);

		first.Should().NotBe(second);
	}

	[Theory]
	[InlineData(null, SampleSecret, typeof(ArgumentNullException), "payload")]
	[InlineData(SamplePayload, null, typeof(ArgumentNullException), "secret")]
	[InlineData(SamplePayload, "", typeof(ArgumentException), "secret")]
	[InlineData(SamplePayload, "   ", typeof(ArgumentException), "secret")]
	[InlineData(SamplePayload, "\t\r\n", typeof(ArgumentException), "secret")]
	public void ComputeSignature_InvalidArguments_ThrowsExpectedExceptionWithParamName(
		string? payload,
		string? secret,
		Type expectedExceptionType,
		string expectedParamName)
	{
		var action = () => WebhookSigner.ComputeSignature(payload!, secret!);

		action.Should().Throw<ArgumentException>()
			.Where(ex => ex.GetType() == expectedExceptionType && ex.ParamName == expectedParamName);
	}

	public static TheoryData<string?, string?, string?, bool> VerifySignatureCases()
	{
		var validSampleSig = WebhookSigner.ComputeSignature(SamplePayload, SampleSecret);
		var validUnicodeSig = WebhookSigner.ComputeSignature(UnicodePayload, SampleSecret);
		var validEmptyPayloadSig = WebhookSigner.ComputeSignature(string.Empty, SampleSecret);

		var flippedLastChar = validSampleSig[^1] == '0' ? '1' : '0';
		var singleBitFlippedSig = validSampleSig[..^1] + flippedLastChar;
		var sameLengthZerosSig = $"sha256={new string('0', Sha256HexLength)}";

		return new TheoryData<string?, string?, string?, bool>
		{
			// Happy paths
			{ SamplePayload, validSampleSig, SampleSecret, true },
			{ SamplePayload, $"  {validSampleSig}  ", SampleSecret, true },
			{ SamplePayload, $"\t{validSampleSig}\r\n", SampleSecret, true },
			{ UnicodePayload, validUnicodeSig, SampleSecret, true },
			{ string.Empty, validEmptyPayloadSig, SampleSecret, true },

			// Non-happy: single-char payload tampers (start, middle, end, Unicode accent)
			{ """X"paymentId":"PAY-001","settledAmountCents":50000}""", validSampleSig, SampleSecret, false },
			{ """{"paymentId":"PAY-002","settledAmountCents":50000}""", validSampleSig, SampleSecret, false },
			{ """{"paymentId":"PAY-001","settledAmountCents":50001}""", validSampleSig, SampleSecret, false },
			{ UnicodePayload.Replace("María", "Maria", StringComparison.Ordinal), validUnicodeSig, SampleSecret, false },
			{ SamplePayload + " ", validSampleSig, SampleSecret, false },

			// Non-happy: signature tamper & format edge cases (FixedTimeEquals & length checks)
			{ SamplePayload, singleBitFlippedSig, SampleSecret, false },
			{ SamplePayload, sameLengthZerosSig, SampleSecret, false },
			{ SamplePayload, validSampleSig.ToUpperInvariant(), SampleSecret, false },
			{ SamplePayload, validSampleSig["sha256=".Length..], SampleSecret, false },
			{ SamplePayload, $"sha512={validSampleSig["sha256=".Length..]}", SampleSecret, false },
			{ SamplePayload, validSampleSig + "0", SampleSecret, false },
			{ SamplePayload, validSampleSig[..^1], SampleSecret, false },
			{ SamplePayload, "sha256=deadbeef", SampleSecret, false },
			{ SamplePayload, "invalid-header-format", SampleSecret, false },

			// Non-happy: wrong secret or missing/blank inputs
			{ SamplePayload, validSampleSig, "wrong-secret", false },
			{ SamplePayload, validSampleSig, SampleSecret.ToUpperInvariant(), false },
			{ SamplePayload, null, SampleSecret, false },
			{ SamplePayload, "", SampleSecret, false },
			{ SamplePayload, "   ", SampleSecret, false },
			{ null, validSampleSig, SampleSecret, false },
			{ SamplePayload, validSampleSig, "", false },
			{ SamplePayload, validSampleSig, "   ", false },
			{ SamplePayload, validSampleSig, null, false },
		};
	}

	[Theory]
	[MemberData(nameof(VerifySignatureCases))]
	public void VerifySignature_ExhaustiveCases_ReturnsExpectedResult(
		string? payload,
		string? signatureHeader,
		string? secret,
		bool expectedValid)
	{
		WebhookSigner.VerifySignature(payload, signatureHeader, secret).Should().Be(expectedValid);
	}
}
