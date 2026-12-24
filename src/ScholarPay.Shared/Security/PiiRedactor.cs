using System.Text.RegularExpressions;

namespace ScholarPay.Shared.Security;

public static partial class PiiRedactor
{
	private const string RedactedPlaceholder = "[redacted]";
	private const string MissingTokenPlaceholder = "[none]";
	private const string MaskedEmailFallback = "***@***";
	private const string MaskedTokenFallback = "****";
	private const int MinLocalEmailPrefixLength = 1;
	private const int MinVisibleTokenLength = 8;
	private const int VisibleTokenEdgeChars = 4;

	private static readonly Regex RawPanPattern = RawPanRegex();
	private static readonly Regex ValidTokenPattern = ValidTokenRegex();

	public static string MaskEmail(string? email)
	{
		if (string.IsNullOrWhiteSpace(email))
		{
			return RedactedPlaceholder;
		}

		var trimmed = email.Trim();
		var atIndex = trimmed.IndexOf('@', StringComparison.Ordinal);
		if (atIndex <= MinLocalEmailPrefixLength || atIndex >= trimmed.Length - 1)
		{
			return MaskedEmailFallback;
		}

		var local = trimmed[..atIndex];
		var domain = trimmed[(atIndex + 1)..];
		return $"{local[0]}***@{domain}";
	}

	public static string MaskToken(string? token)
	{
		if (string.IsNullOrWhiteSpace(token))
		{
			return MissingTokenPlaceholder;
		}

		var trimmed = token.Trim();
		if (RawPanPattern.IsMatch(trimmed))
		{
			return RedactedPlaceholder;
		}

		if (trimmed.Length <= MinVisibleTokenLength)
		{
			return MaskedTokenFallback;
		}

		return $"{trimmed[..VisibleTokenEdgeChars]}{MaskedTokenFallback}{trimmed[^VisibleTokenEdgeChars..]}";
	}

	public static string MaskName(string? fullName)
	{
		if (string.IsNullOrWhiteSpace(fullName))
		{
			return RedactedPlaceholder;
		}

		var parts = fullName.Split(' ', StringSplitOptions.RemoveEmptyEntries);
		return string.Join(' ', parts.Select(part => $"{part[0]}***"));
	}

	public static bool IsSafePaymentToken(string? token)
	{
		if (string.IsNullOrWhiteSpace(token))
		{
			return false;
		}

		if (RawPanPattern.IsMatch(token))
		{
			return false;
		}

		return ValidTokenPattern.IsMatch(token);
	}

	[GeneratedRegex(@"(?<!\d)(?:\d[ -]*?){13,19}(?!\d)", RegexOptions.Compiled)]
	private static partial Regex RawPanRegex();

	[GeneratedRegex(@"\Atok_(card|ach)_[a-zA-Z0-9]{6,32}\z", RegexOptions.Compiled)]
	private static partial Regex ValidTokenRegex();
}
