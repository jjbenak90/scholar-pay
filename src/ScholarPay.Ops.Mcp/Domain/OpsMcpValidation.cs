using System.Text.RegularExpressions;

namespace ScholarPay.Ops.Mcp.Domain;

public sealed record ValidationOutcome(bool IsValid, string? ErrorMessage = null)
{
	public static ValidationOutcome Valid { get; } = new(true);
	public static ValidationOutcome Invalid(string errorMessage) => new(false, errorMessage);
}

public static partial class OpsMcpValidation
{
	public static ValidationOutcome ValidateEntityId(string? value, string fieldName)
	{
		if (string.IsNullOrWhiteSpace(value))
		{
			return ValidationOutcome.Invalid($"{fieldName} is required.");
		}

		var trimmed = value.Trim();
		if (!EntityIdRegex().IsMatch(trimmed))
		{
			return ValidationOutcome.Invalid(
				$"{fieldName} must contain only ASCII letters, digits, hyphens, or underscores (2 to 64 characters).");
		}

		return ValidationOutcome.Valid;
	}

	public static ValidationOutcome ValidateReasonCode(string? reasonCode)
	{
		if (string.IsNullOrWhiteSpace(reasonCode))
		{
			return ValidationOutcome.Invalid("ReasonCode is required for audited compliance actions.");
		}

		var trimmed = reasonCode.Trim();
		if (trimmed.Length is < OpsMcpConstants.MinReasonCodeLength or > OpsMcpConstants.MaxReasonCodeLength
			|| !ReasonCodeRegex().IsMatch(trimmed))
		{
			return ValidationOutcome.Invalid(
				$"ReasonCode must be {OpsMcpConstants.MinReasonCodeLength} to {OpsMcpConstants.MaxReasonCodeLength} ASCII letters, digits, underscores, or hyphens.");
		}

		return ValidationOutcome.Valid;
	}

	public static ValidationOutcome ValidateNotes(string? notes)
	{
		if (notes is not null && notes.Trim().Length > OpsMcpConstants.MaxNotesLength)
		{
			return ValidationOutcome.Invalid($"Notes must be at most {OpsMcpConstants.MaxNotesLength} characters.");
		}

		return ValidationOutcome.Valid;
	}

	public static int ClampLimit(int? limit)
	{
		var resolved = limit ?? OpsMcpConstants.DefaultQueryLimit;
		return Math.Clamp(resolved, OpsMcpConstants.MinQueryLimit, OpsMcpConstants.MaxQueryLimit);
	}

	[GeneratedRegex(@"^[A-Za-z0-9_-]{2,64}$", RegexOptions.CultureInvariant)]
	private static partial Regex EntityIdRegex();

	[GeneratedRegex(@"^[A-Za-z0-9_-]{2,64}$", RegexOptions.CultureInvariant)]
	private static partial Regex ReasonCodeRegex();
}
