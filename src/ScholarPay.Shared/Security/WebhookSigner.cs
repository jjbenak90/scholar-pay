using System.Security.Cryptography;
using System.Text;
using ScholarPay.Shared.Contracts;

namespace ScholarPay.Shared.Security;

public static class WebhookSigner
{
	public const string SignatureHeaderName = HeaderNames.WebhookSignature;
	private const string SignaturePrefix = "sha256=";

	public static string ComputeSignature(string payload, string secret)
	{
		ArgumentNullException.ThrowIfNull(payload);
		ArgumentException.ThrowIfNullOrWhiteSpace(secret);

		var keyBytes = Encoding.UTF8.GetBytes(secret);
		var payloadBytes = Encoding.UTF8.GetBytes(payload);
		var hash = HMACSHA256.HashData(keyBytes, payloadBytes);
		return $"{SignaturePrefix}{Convert.ToHexStringLower(hash)}";
	}

	public static bool VerifySignature(string? payload, string? signatureHeader, string? secret)
	{
		if (payload is null || string.IsNullOrWhiteSpace(signatureHeader) || string.IsNullOrWhiteSpace(secret))
		{
			return false;
		}

		var expected = ComputeSignature(payload, secret);
		var expectedBytes = Encoding.UTF8.GetBytes(expected);
		var actualBytes = Encoding.UTF8.GetBytes(signatureHeader.Trim());

		if (expectedBytes.Length != actualBytes.Length)
		{
			return false;
		}

		return CryptographicOperations.FixedTimeEquals(expectedBytes, actualBytes);
	}
}
