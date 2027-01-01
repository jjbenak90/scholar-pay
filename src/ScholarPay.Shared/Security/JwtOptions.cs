namespace ScholarPay.Shared.Security;

public sealed class JwtOptions
{
	public const string SectionName = "Jwt";
	public const int DefaultTokenLifetimeMinutes = 480;
	public const int MinSigningKeyBytes = 32;
	public const int NotBeforeOffsetMinutes = 1;
	public const int ClockSkewSeconds = 30;

	public string Issuer { get; init; } = "ScholarPay.Auth";
	public string Audience { get; init; } = "ScholarPay.Clients";
	public string SigningKey { get; init; } = "ScholarPay-Dev-SigningKey-ReplaceInProduction-2026!";
	public int TokenLifetimeMinutes { get; init; } = DefaultTokenLifetimeMinutes;
}
