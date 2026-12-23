using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using FluentAssertions;
using Microsoft.IdentityModel.Tokens;
using ScholarPay.Shared.Security;
using Xunit;

namespace ScholarPay.UnitTests.Security;

public sealed class JwtAuthTests
{
	private static JwtOptions MakeJwtOptions(string? signingKey = null) =>
		new()
		{
			Issuer = "ScholarPay.Test.Auth",
			Audience = "ScholarPay.Test.Clients",
			SigningKey = signingKey ?? "UnitTest-SigningKey-MustBeAtLeast32BytesLong-2026!",
			TokenLifetimeMinutes = 60,
		};

	[Fact]
	public void IssueToken_ValidFamilyUser_ReturnsValidatedJwtWithExpectedClaims()
	{
		var options = MakeJwtOptions();
		var service = new JwtTokenService(options);

		var rawToken = service.IssueToken("fam-001", "Jordan Rivera", "jordan@example.com", Roles.Family);

		var handler = new JwtSecurityTokenHandler();
		var principal = handler.ValidateToken(
			rawToken,
			JwtTokenService.CreateTokenValidationParameters(options),
			out var validatedToken);

		validatedToken.Should().BeOfType<JwtSecurityToken>();
		principal.FindFirstValue(ClaimTypes.NameIdentifier).Should().Be("fam-001");
		principal.FindFirstValue(ClaimTypes.Name).Should().Be("Jordan Rivera");
		principal.FindFirstValue(ClaimTypes.Email).Should().Be("jordan@example.com");
		principal.FindFirstValue(ClaimTypes.Role).Should().Be(Roles.Family);
		principal.IsInRole(Roles.Family).Should().BeTrue();
		principal.IsInRole(Roles.Admin).Should().BeFalse();
	}

	[Fact]
	public void IssueToken_ValidAdminUser_AssignsAdminRoleClaim()
	{
		var options = MakeJwtOptions();
		var service = new JwtTokenService(options);

		var rawToken = service.IssueToken("adm-001", "Alex Chen", "alex.admin@lincoln.edu", Roles.Admin);

		var handler = new JwtSecurityTokenHandler();
		var principal = handler.ValidateToken(
			rawToken,
			JwtTokenService.CreateTokenValidationParameters(options),
			out _);

		principal.IsInRole(Roles.Admin).Should().BeTrue();
	}

	[Fact]
	public void ValidateToken_WrongSigningKey_ThrowsInvalidSignatureException()
	{
		var issuerOptions = MakeJwtOptions("Primary-SigningKey-AtLeast32BytesLong-2026!");
		var wrongKeyOptions = MakeJwtOptions("Different-SigningKey-AtLeast32BytesLong-2026!");
		var service = new JwtTokenService(issuerOptions);

		var rawToken = service.IssueToken("fam-001", "Jordan Rivera", "jordan@example.com", Roles.Family);
		var handler = new JwtSecurityTokenHandler();

		var validateAction = () => handler.ValidateToken(
			rawToken,
			JwtTokenService.CreateTokenValidationParameters(wrongKeyOptions),
			out _);

		validateAction.Should().Throw<SecurityTokenInvalidSignatureException>();
	}

	[Fact]
	public void ValidateToken_TamperedRolePayload_ThrowsInvalidSignatureException()
	{
		var options = MakeJwtOptions();
		var service = new JwtTokenService(options);

		var rawToken = service.IssueToken("fam-001", "Jordan Rivera", "jordan@example.com", Roles.Family);
		var parts = rawToken.Split('.');
		var decodedPayload = Encoding.UTF8.GetString(Base64UrlEncoder.DecodeBytes(parts[1]));
		var tamperedPayload = decodedPayload.Replace(Roles.Family, Roles.Admin, StringComparison.Ordinal);
		var tamperedToken = $"{parts[0]}.{Base64UrlEncoder.Encode(tamperedPayload)}.{parts[2]}";

		var handler = new JwtSecurityTokenHandler();
		var validateAction = () => handler.ValidateToken(
			tamperedToken,
			JwtTokenService.CreateTokenValidationParameters(options),
			out _);

		validateAction.Should().Throw<SecurityTokenInvalidSignatureException>();
	}

	[Fact]
	public void IssueToken_UnsupportedRole_ThrowsArgumentException()
	{
		var service = new JwtTokenService(MakeJwtOptions());

		var action = () => service.IssueToken("usr-001", "Sam Taylor", "sam@example.com", "SuperUser");

		action.Should().Throw<ArgumentException>();
	}

	[Fact]
	public void Constructor_ShortSigningKey_ThrowsArgumentException()
	{
		var action = () => new JwtTokenService(MakeJwtOptions("too-short-key"));

		action.Should().Throw<ArgumentException>();
	}
}
