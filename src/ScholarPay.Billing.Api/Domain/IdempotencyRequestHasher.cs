using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace ScholarPay.Billing.Api.Domain;

public static class IdempotencyRequestHasher
{
	public static string ComputePaymentHash(
		string enrollmentId,
		int installmentNumber,
		long amountCents,
		string currency,
		string paymentMethodToken)
	{
		ArgumentException.ThrowIfNullOrWhiteSpace(enrollmentId);
		ArgumentException.ThrowIfNullOrWhiteSpace(currency);
		ArgumentException.ThrowIfNullOrWhiteSpace(paymentMethodToken);

		var canonical = string.Join(
			'|',
			Frame(enrollmentId.Trim()),
			Frame(installmentNumber.ToString(CultureInfo.InvariantCulture)),
			Frame(amountCents.ToString(CultureInfo.InvariantCulture)),
			Frame(currency.Trim().ToUpperInvariant()),
			Frame(paymentMethodToken.Trim()));

		var hashBytes = SHA256.HashData(Encoding.UTF8.GetBytes(canonical));
		return Convert.ToHexStringLower(hashBytes);
	}

	private static string Frame(string value) =>
		$"{value.Length.ToString(CultureInfo.InvariantCulture)}:{value}";
}
