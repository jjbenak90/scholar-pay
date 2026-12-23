using FluentAssertions;
using ScholarPay.Shared.Security;
using Xunit;

namespace ScholarPay.UnitTests.Security;

public sealed class WebhookSignerTests
{
	private const string SampleSecret = "test-webhook-secret-2026";
	private const string SamplePayload = """{"paymentId":"PAY-001","settledAmountCents":50000}""";
	private const int ExpectedSignatureLength = 71;

	[Fact]
	public void ComputeSignature_ValidPayloadAndSecret_ReturnsDeterministicSha256Hex()
	{
		var first = WebhookSigner.ComputeSignature(SamplePayload, SampleSecret);
		var second = WebhookSigner.ComputeSignature(SamplePayload, SampleSecret);

		first.Should().Be(second);
		first.Should().StartWith("sha256=");
		first.Should().HaveLength(ExpectedSignatureLength);
	}

	[Fact]
	public void VerifySignature_MatchingSignature_ReturnsTrue()
	{
		var signature = WebhookSigner.ComputeSignature(SamplePayload, SampleSecret);

		WebhookSigner.VerifySignature(SamplePayload, signature, SampleSecret).Should().BeTrue();
		WebhookSigner.VerifySignature(SamplePayload, $"  {signature}  ", SampleSecret).Should().BeTrue();
	}

	[Fact]
	public void VerifySignature_TamperedPayloadAmount_ReturnsFalse()
	{
		var signature = WebhookSigner.ComputeSignature(SamplePayload, SampleSecret);
		const string tamperedPayload = """{"paymentId":"PAY-001","settledAmountCents":50001}""";

		WebhookSigner.VerifySignature(tamperedPayload, signature, SampleSecret).Should().BeFalse();
	}

	[Fact]
	public void VerifySignature_WrongSecret_ReturnsFalse()
	{
		var signature = WebhookSigner.ComputeSignature(SamplePayload, SampleSecret);

		WebhookSigner.VerifySignature(SamplePayload, signature, "wrong-secret").Should().BeFalse();
	}

	[Theory]
	[InlineData(null)]
	[InlineData("")]
	[InlineData("   ")]
	[InlineData("sha256=deadbeef")]
	[InlineData("invalid-header-format")]
	public void VerifySignature_MissingOrMalformedHeader_ReturnsFalse(string? badHeader)
	{
		WebhookSigner.VerifySignature(SamplePayload, badHeader, SampleSecret).Should().BeFalse();
	}

	[Fact]
	public void VerifySignature_NullPayloadOrEmptySecret_ReturnsFalse()
	{
		var signature = WebhookSigner.ComputeSignature(SamplePayload, SampleSecret);

		WebhookSigner.VerifySignature(null, signature, SampleSecret).Should().BeFalse();
		WebhookSigner.VerifySignature(SamplePayload, signature, "").Should().BeFalse();
		WebhookSigner.VerifySignature(SamplePayload, signature, null).Should().BeFalse();
	}

	[Fact]
	public void ComputeSignature_NullPayloadOrBlankSecret_ThrowsArgumentException()
	{
		var nullPayloadAction = () => WebhookSigner.ComputeSignature(null!, SampleSecret);
		var blankSecretAction = () => WebhookSigner.ComputeSignature(SamplePayload, "   ");

		nullPayloadAction.Should().Throw<ArgumentNullException>();
		blankSecretAction.Should().Throw<ArgumentException>();
	}
}
