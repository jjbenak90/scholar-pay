using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using FluentAssertions;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authorization.Infrastructure;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Microsoft.IdentityModel.Tokens;
using ScholarPay.Shared.Security;
using Xunit;

namespace ScholarPay.UnitTests.Security;

[Trait("Category", "Security")]
public sealed class JwtAuthTests
{
	private const string DefaultTestSigningKey = "UnitTest-SigningKey-MustBeAtLeast32BytesLong-2026!";

	private static JwtOptions MakeJwtOptions(
		string? signingKey = null,
		string? issuer = null,
		string? audience = null,
		int tokenLifetimeMinutes = 60) =>
		new()
		{
			Issuer = issuer ?? "ScholarPay.Test.Auth",
			Audience = audience ?? "ScholarPay.Test.Clients",
			SigningKey = signingKey ?? DefaultTestSigningKey,
			TokenLifetimeMinutes = tokenLifetimeMinutes,
		};

	[Fact]
	public void DefaultJwtOptions_HaveNonEmptySafeDefaults()
	{
		var defaults = new JwtOptions();

		defaults.Issuer.Should().Be("ScholarPay.Auth");
		defaults.Audience.Should().Be("ScholarPay.Clients");
		Encoding.UTF8.GetByteCount(defaults.SigningKey).Should().BeGreaterThanOrEqualTo(JwtOptions.MinSigningKeyBytes);
		defaults.TokenLifetimeMinutes.Should().Be(JwtOptions.DefaultTokenLifetimeMinutes);
	}

	[Theory]
	// Happy paths across both roles, Unicode names, + aliases, and lifetime boundaries
	[InlineData("fam-001", "Jordan Rivera", "jordan@example.com", Roles.Family, 60)]
	[InlineData("adm-001", "Alex Chen", "alex.admin@lincoln.edu", Roles.Admin, 60)]
	[InlineData("fam-002", "María Núñez", "maria+tuition@sub.heartland.edu", Roles.Family, 1)]
	[InlineData("u", "A", "a@b.c", Roles.Admin, JwtOptions.DefaultTokenLifetimeMinutes)]
	public void IssueToken_ValidIdentitiesAndRoles_ProducesVerifiedHs256JwtWithUniqueJti(
		string userId,
		string displayName,
		string email,
		string role,
		int tokenLifetimeMinutes)
	{
		var options = MakeJwtOptions(tokenLifetimeMinutes: tokenLifetimeMinutes);
		var service = new JwtTokenService(options);

		var firstToken = service.IssueToken(userId, displayName, email, role);
		var secondToken = service.IssueToken(userId, displayName, email, role);

		var handler = new JwtSecurityTokenHandler();
		var validationParameters = JwtTokenService.CreateTokenValidationParameters(options);

		var firstPrincipal = handler.ValidateToken(firstToken, validationParameters, out var validatedToken);
		var secondPrincipal = handler.ValidateToken(secondToken, validationParameters, out _);

		var jwt = validatedToken.Should().BeOfType<JwtSecurityToken>().Subject;
		jwt.Header.Alg.Should().Be(SecurityAlgorithms.HmacSha256);
		jwt.Subject.Should().Be(userId);
		firstPrincipal.FindFirstValue(ClaimTypes.NameIdentifier).Should().Be(userId);
		firstPrincipal.FindFirstValue(ClaimTypes.Name).Should().Be(displayName);
		firstPrincipal.FindFirstValue(ClaimTypes.Email).Should().Be(email);
		firstPrincipal.FindFirstValue(ClaimTypes.Role).Should().Be(role);
		firstPrincipal.IsInRole(Roles.Family).Should().Be(string.Equals(role, Roles.Family, StringComparison.Ordinal));
		firstPrincipal.IsInRole(Roles.Admin).Should().Be(string.Equals(role, Roles.Admin, StringComparison.Ordinal));

		var expectedSpan = TimeSpan.FromMinutes(tokenLifetimeMinutes + JwtOptions.NotBeforeOffsetMinutes);
		(jwt.ValidTo - jwt.ValidFrom).Should().BeCloseTo(expectedSpan, TimeSpan.FromSeconds(1));

		var firstJti = firstPrincipal.FindFirstValue(JwtRegisteredClaimNames.Jti);
		var secondJti = secondPrincipal.FindFirstValue(JwtRegisteredClaimNames.Jti);
		firstJti.Should().NotBeNullOrWhiteSpace();
		secondJti.Should().NotBe(firstJti);
	}

	public static TheoryData<string, bool> SigningKeyByteBoundaryCases() =>
		new()
		{
			// Non-happy: below 32 UTF-8 bytes
			{ "k", false },
			{ new string('k', 16), false },
			{ new string('k', JwtOptions.MinSigningKeyBytes - 1), false }, // 31 ASCII bytes
			{ new string('é', (JwtOptions.MinSigningKeyBytes / 2) - 1), false }, // 30 UTF-8 bytes

			// Happy / Edge: at or above 32 UTF-8 bytes
			{ new string('k', JwtOptions.MinSigningKeyBytes), true }, // exact 32 ASCII bytes
			{ new string('é', JwtOptions.MinSigningKeyBytes / 2), true }, // 16 chars == exact 32 UTF-8 bytes
			{ new string('k', JwtOptions.MinSigningKeyBytes + 1), true }, // 33 ASCII bytes
			{ new string('k', 64), true },
		};

	[Theory]
	[MemberData(nameof(SigningKeyByteBoundaryCases))]
	public void Constructor_SigningKeyByteLengths_Enforces32Utf8ByteMinimum(
		string signingKey,
		bool expectedValid)
	{
		var action = () => new JwtTokenService(MakeJwtOptions(signingKey: signingKey));

		if (expectedValid)
		{
			action.Should().NotThrow();
		}
		else
		{
			action.Should().Throw<ArgumentException>().WithMessage("*32*");
		}
	}

	public static TheoryData<JwtOptions?, Type> InvalidConstructorOptionsCases() =>
		new()
		{
			{ null, typeof(ArgumentNullException) },
			{ new JwtOptions { Issuer = "", Audience = "Aud", SigningKey = DefaultTestSigningKey }, typeof(ArgumentException) },
			{ new JwtOptions { Issuer = "   ", Audience = "Aud", SigningKey = DefaultTestSigningKey }, typeof(ArgumentException) },
			{ new JwtOptions { Issuer = "Iss", Audience = "", SigningKey = DefaultTestSigningKey }, typeof(ArgumentException) },
			{ new JwtOptions { Issuer = "Iss", Audience = "   ", SigningKey = DefaultTestSigningKey }, typeof(ArgumentException) },
			{ new JwtOptions { Issuer = "Iss", Audience = "Aud", SigningKey = "" }, typeof(ArgumentException) },
			{ new JwtOptions { Issuer = "Iss", Audience = "Aud", SigningKey = "   " }, typeof(ArgumentException) },
			{ MakeJwtOptions(tokenLifetimeMinutes: 0), typeof(ArgumentOutOfRangeException) },
			{ MakeJwtOptions(tokenLifetimeMinutes: -1), typeof(ArgumentOutOfRangeException) },
			{ MakeJwtOptions(tokenLifetimeMinutes: int.MinValue), typeof(ArgumentOutOfRangeException) },
		};

	[Theory]
	[MemberData(nameof(InvalidConstructorOptionsCases))]
	public void Constructor_InvalidOptions_ThrowsExpectedException(
		JwtOptions? options,
		Type expectedExceptionType)
	{
		var action = () => new JwtTokenService(options!);

		action.Should().Throw<ArgumentException>()
			.Where(ex => ex.GetType() == expectedExceptionType && !string.IsNullOrWhiteSpace(ex.Message));
	}

	[Theory]
	// Missing/blank identity fields
	[InlineData(null, "Jordan", "jordan@example.com", Roles.Family)]
	[InlineData("", "Jordan", "jordan@example.com", Roles.Family)]
	[InlineData("   ", "Jordan", "jordan@example.com", Roles.Family)]
	[InlineData("fam-001", null, "jordan@example.com", Roles.Family)]
	[InlineData("fam-001", "", "jordan@example.com", Roles.Family)]
	[InlineData("fam-001", "   ", "jordan@example.com", Roles.Family)]
	[InlineData("fam-001", "Jordan", null, Roles.Family)]
	[InlineData("fam-001", "Jordan", "", Roles.Family)]
	[InlineData("fam-001", "Jordan", "   ", Roles.Family)]
	[InlineData("fam-001", "Jordan", "jordan@example.com", null)]
	[InlineData("fam-001", "Jordan", "jordan@example.com", "")]
	[InlineData("fam-001", "Jordan", "jordan@example.com", "   ")]
	// Unsupported / wrong-case / padded roles
	[InlineData("fam-001", "Jordan", "jordan@example.com", "SuperUser")]
	[InlineData("fam-001", "Jordan", "jordan@example.com", "Guest")]
	[InlineData("fam-001", "Jordan", "jordan@example.com", "family")]
	[InlineData("fam-001", "Jordan", "jordan@example.com", "ADMIN")]
	[InlineData("fam-001", "Jordan", "jordan@example.com", "Family ")]
	public void IssueToken_InvalidArgumentsOrRole_ThrowsArgumentException(
		string? userId,
		string? displayName,
		string? email,
		string? role)
	{
		var service = new JwtTokenService(MakeJwtOptions());

		var action = () => service.IssueToken(userId!, displayName!, email!, role!);

		action.Should().Throw<ArgumentException>();
	}

	[Fact]
	public void CreateTokenValidationParameters_NullOptions_ThrowsArgumentNullException()
	{
		var action = () => JwtTokenService.CreateTokenValidationParameters(null!);

		action.Should().Throw<ArgumentNullException>();
	}

	[Fact]
	public void CreateTokenValidationParameters_EnablesAllSecurityFlagsAndPinsHs256()
	{
		var options = MakeJwtOptions();
		var parameters = JwtTokenService.CreateTokenValidationParameters(options);

		parameters.ValidateIssuer.Should().BeTrue();
		parameters.ValidIssuer.Should().Be(options.Issuer);
		parameters.ValidateAudience.Should().BeTrue();
		parameters.ValidAudience.Should().Be(options.Audience);
		parameters.ValidateIssuerSigningKey.Should().BeTrue();
		parameters.ValidateLifetime.Should().BeTrue();
		parameters.ValidAlgorithms.Should().ContainSingle().Which.Should().Be(SecurityAlgorithms.HmacSha256);
		parameters.ClockSkew.Should().Be(TimeSpan.FromSeconds(JwtOptions.ClockSkewSeconds));
		parameters.RoleClaimType.Should().Be(ClaimTypes.Role);
		parameters.NameClaimType.Should().Be(ClaimTypes.Name);
	}

	public static TheoryData<string, JwtOptions, Type> InvalidTokenValidationCases()
	{
		var options = MakeJwtOptions();
		var service = new JwtTokenService(options);
		var validToken = service.IssueToken("fam-001", "Jordan Rivera", "jordan@example.com", Roles.Family);
		var parts = validToken.Split('.');

		var decodedPayload = Encoding.UTF8.GetString(Base64UrlEncoder.DecodeBytes(parts[1]));
		var tamperedRoleToken = $"{parts[0]}.{Base64UrlEncoder.Encode(decodedPayload.Replace(Roles.Family, Roles.Admin, StringComparison.Ordinal))}.{parts[2]}";
		var tamperedSubToken = $"{parts[0]}.{Base64UrlEncoder.Encode(decodedPayload.Replace("fam-001", "adm-001", StringComparison.Ordinal))}.{parts[2]}";
		var truncatedSigToken = $"{parts[0]}.{parts[1]}.{parts[2][..^4]}";

		var handler = new JwtSecurityTokenHandler();
		var key = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(options.SigningKey));
		var hs256Credentials = new SigningCredentials(key, SecurityAlgorithms.HmacSha256);

		var expiredToken = handler.WriteToken(new JwtSecurityToken(
			issuer: options.Issuer,
			audience: options.Audience,
			notBefore: DateTime.UtcNow.AddMinutes(-20),
			expires: DateTime.UtcNow.AddMinutes(-5),
			signingCredentials: hs256Credentials));

		var futureNbfToken = handler.WriteToken(new JwtSecurityToken(
			issuer: options.Issuer,
			audience: options.Audience,
			notBefore: DateTime.UtcNow.AddMinutes(10),
			expires: DateTime.UtcNow.AddMinutes(20),
			signingCredentials: hs256Credentials));

		var unsignedHeader = Base64UrlEncoder.Encode("""{"alg":"none","typ":"JWT"}""");
		var unsignedPayload = Base64UrlEncoder.Encode(
			$$"""{"sub":"adm-001","iss":"{{options.Issuer}}","aud":"{{options.Audience}}","exp":{{DateTimeOffset.UtcNow.AddHours(1).ToUnixTimeSeconds()}}}""");
		var algNoneToken = $"{unsignedHeader}.{unsignedPayload}.";

		var wideKey = new SymmetricSecurityKey(
			Encoding.UTF8.GetBytes(options.SigningKey + "-ExtraEntropyForHs384AndHs512Requirement!"));
		var hs384Token = handler.WriteToken(new JwtSecurityToken(
			issuer: options.Issuer,
			audience: options.Audience,
			notBefore: DateTime.UtcNow.AddMinutes(-1),
			expires: DateTime.UtcNow.AddMinutes(30),
			signingCredentials: new SigningCredentials(wideKey, SecurityAlgorithms.HmacSha384)));

		var hs512Token = handler.WriteToken(new JwtSecurityToken(
			issuer: options.Issuer,
			audience: options.Audience,
			notBefore: DateTime.UtcNow.AddMinutes(-1),
			expires: DateTime.UtcNow.AddMinutes(30),
			signingCredentials: new SigningCredentials(wideKey, SecurityAlgorithms.HmacSha512)));

		return new TheoryData<string, JwtOptions, Type>
		{
			// Signature & claim tampering attacks
			{ validToken, MakeJwtOptions(signingKey: "Different-SigningKey-AtLeast32BytesLong-2026!"), typeof(SecurityTokenInvalidSignatureException) },
			{ tamperedRoleToken, options, typeof(SecurityTokenInvalidSignatureException) },
			{ tamperedSubToken, options, typeof(SecurityTokenInvalidSignatureException) },
			{ truncatedSigToken, options, typeof(SecurityTokenInvalidSignatureException) },

			// Issuer & audience mismatch
			{ validToken, MakeJwtOptions(issuer: "Wrong.Issuer"), typeof(SecurityTokenInvalidIssuerException) },
			{ validToken, MakeJwtOptions(audience: "Wrong.Audience"), typeof(SecurityTokenInvalidAudienceException) },

			// Lifetime window violations
			{ expiredToken, options, typeof(SecurityTokenExpiredException) },
			{ futureNbfToken, options, typeof(SecurityTokenNotYetValidException) },

			// Algorithm confusion & downgrade attacks
			{ algNoneToken, options, typeof(SecurityTokenException) },
			{ hs384Token, options, typeof(SecurityTokenException) },
			{ hs512Token, options, typeof(SecurityTokenException) },

			// Malformed JWT syntax
			{ "not-a-jwt-token", options, typeof(SecurityTokenMalformedException) },
			{ "only.two", options, typeof(SecurityTokenMalformedException) },
		};
	}

	[Theory]
	[MemberData(nameof(InvalidTokenValidationCases))]
	public void ValidateToken_InvalidOrTamperedTokens_ThrowsExpectedSecurityTokenException(
		string rawToken,
		JwtOptions validatorOptions,
		Type expectedBaseExceptionType)
	{
		var handler = new JwtSecurityTokenHandler();
		var parameters = JwtTokenService.CreateTokenValidationParameters(validatorOptions);

		var action = () => handler.ValidateToken(rawToken, parameters, out _);

		action.Should().Throw<Exception>()
			.Where(ex => expectedBaseExceptionType.IsAssignableFrom(ex.GetType()));
	}

	[Theory]
	[InlineData(true, false)]
	[InlineData(false, true)]
	public void AddScholarPayAuth_NullArguments_ThrowsArgumentNullException(
		bool passNullServices,
		bool passNullConfiguration)
	{
		var services = passNullServices ? null : new ServiceCollection();
		var config = passNullConfiguration ? null : new ConfigurationBuilder().Build();

		var action = () => AuthExtensions.AddScholarPayAuth(services!, config!);

		action.Should().Throw<ArgumentNullException>();
	}

	public static TheoryData<Dictionary<string, string?>, string, string, string, int> AuthConfigurationCases()
	{
		var defaults = new JwtOptions();
		const string configKey = "Config-SigningKey-AtLeast32BytesLong-2026!";
		const string envKey = "EnvOverride-SigningKey-AtLeast32BytesLong-2026!";

		return new TheoryData<Dictionary<string, string?>, string, string, string, int>
		{
			// Empty configuration -> falls back to safe defaults
			{
				new Dictionary<string, string?>(),
				defaults.Issuer,
				defaults.Audience,
				defaults.SigningKey,
				defaults.TokenLifetimeMinutes
			},
			// Custom Jwt:* section without env override
			{
				new Dictionary<string, string?>
				{
					["Jwt:Issuer"] = "Custom.Issuer",
					["Jwt:Audience"] = "Custom.Audience",
					["Jwt:SigningKey"] = configKey,
					["Jwt:TokenLifetimeMinutes"] = "90",
				},
				"Custom.Issuer",
				"Custom.Audience",
				configKey,
				90
			},
			// Custom Jwt:* section + JWT_SIGNING_KEY env override
			{
				new Dictionary<string, string?>
				{
					["Jwt:Issuer"] = "Custom.Issuer",
					["Jwt:Audience"] = "Custom.Audience",
					["Jwt:SigningKey"] = configKey,
					["Jwt:TokenLifetimeMinutes"] = "120",
					["JWT_SIGNING_KEY"] = envKey,
				},
				"Custom.Issuer",
				"Custom.Audience",
				envKey,
				120
			},
			// Blank/whitespace JWT_SIGNING_KEY ignored -> preserves bound config signing key
			{
				new Dictionary<string, string?>
				{
					["Jwt:SigningKey"] = configKey,
					["JWT_SIGNING_KEY"] = "   ",
				},
				defaults.Issuer,
				defaults.Audience,
				configKey,
				defaults.TokenLifetimeMinutes
			},
			// Defaults + JWT_SIGNING_KEY env override only
			{
				new Dictionary<string, string?>
				{
					["JWT_SIGNING_KEY"] = envKey,
				},
				defaults.Issuer,
				defaults.Audience,
				envKey,
				defaults.TokenLifetimeMinutes
			},
		};
	}

	[Theory]
	[MemberData(nameof(AuthConfigurationCases))]
	public async Task AddScholarPayAuth_ConfigurationCombinations_ResolvesExpectedOptions(
		Dictionary<string, string?> settings,
		string expectedIssuer,
		string expectedAudience,
		string expectedSigningKey,
		int expectedLifetimeMinutes)
	{
		var config = new ConfigurationBuilder()
			.AddInMemoryCollection(settings)
			.Build();

		var services = new ServiceCollection();
		services.AddScholarPayAuth(config);
		await using var provider = services.BuildServiceProvider();

		var resolved = provider.GetRequiredService<JwtOptions>();
		resolved.Issuer.Should().Be(expectedIssuer);
		resolved.Audience.Should().Be(expectedAudience);
		resolved.SigningKey.Should().Be(expectedSigningKey);
		resolved.TokenLifetimeMinutes.Should().Be(expectedLifetimeMinutes);
	}

	[Theory]
	[InlineData(AuthPolicies.FamilyOrAdmin, new[] { Roles.Family, Roles.Admin })]
	[InlineData(AuthPolicies.AdminOnly, new[] { Roles.Admin })]
	public async Task AddScholarPayAuth_AuthorizationPolicies_RequireExpectedRoles(
		string policyName,
		string[] expectedRoles)
	{
		var services = new ServiceCollection();
		services.AddScholarPayAuth(new ConfigurationBuilder().Build());
		await using var provider = services.BuildServiceProvider();

		var policyProvider = provider.GetRequiredService<IAuthorizationPolicyProvider>();
		var policy = await policyProvider.GetPolicyAsync(policyName);

		policy.Should().NotBeNull();
		policy!.Requirements
			.OfType<RolesAuthorizationRequirement>()
			.Single()
			.AllowedRoles.Should().BeEquivalentTo(expectedRoles);
	}

	[Theory]
	// Happy paths: SignalR hub paths (exact, nested, negotiate, case-insensitive, multi-param)
	[InlineData("/hubs/payments", "?access_token=signalr-jwt-123", "signalr-jwt-123")]
	[InlineData("/HUBS/payments", "?access_token=signalr-jwt-456", "signalr-jwt-456")]
	[InlineData("/hubs/payments/negotiate", "?negotiateVersion=1&access_token=signalr-jwt-789", "signalr-jwt-789")]
	[InlineData("/hubs", "?access_token=root-hub-jwt", "root-hub-jwt")]
	// Edge / non-happy paths: missing/empty token or non-hub routes (never accept query JWT on REST APIs!)
	[InlineData("/hubs/payments", "", null)]
	[InlineData("/hubs/payments", "?access_token=", null)]
	[InlineData("/hubs/payments", "?other_token=ignored", null)]
	[InlineData("/api/payments", "?access_token=should-not-extract", null)]
	[InlineData("/api/hubs/payments", "?access_token=should-not-extract", null)]
	[InlineData("/hubs-other/payments", "?access_token=should-not-extract", null)]
	[InlineData("/hubs2/payments", "?access_token=should-not-extract", null)]
	[InlineData("/", "?access_token=should-not-extract", null)]
	public async Task AddScholarPayAuth_OnMessageReceived_ExtractsQueryTokenOnlyForSignalRHubPaths(
		string requestPath,
		string queryString,
		string? expectedToken)
	{
		var config = new ConfigurationBuilder().Build();
		var services = new ServiceCollection();
		services.AddScholarPayAuth(config);
		await using var provider = services.BuildServiceProvider();

		var bearerOptions = provider
			.GetRequiredService<IOptionsMonitor<JwtBearerOptions>>()
			.Get(JwtBearerDefaults.AuthenticationScheme);

		var httpContext = new DefaultHttpContext();
		httpContext.Request.Path = requestPath;
		httpContext.Request.QueryString = new QueryString(queryString);

		var scheme = new AuthenticationScheme(
			JwtBearerDefaults.AuthenticationScheme,
			JwtBearerDefaults.AuthenticationScheme,
			typeof(JwtBearerHandler));

		var messageContext = new MessageReceivedContext(httpContext, scheme, bearerOptions);
		await bearerOptions.Events.OnMessageReceived(messageContext);

		messageContext.Token.Should().Be(expectedToken);
	}

	[Theory]
	// Valid right after issuance
	[InlineData(0, true, null)]
	// Valid 25s past nominal expiry (inside 30s ClockSkew)
	[InlineData(-3_625, true, null)]
	// Expired 35s past nominal expiry (outside 30s ClockSkew)
	[InlineData(-3_635, false, typeof(SecurityTokenExpiredException))]
	// Issued 85s in future -> nbf is +25s (inside 30s ClockSkew => valid)
	[InlineData(85, true, null)]
	// Issued 95s in future -> nbf is +35s (outside 30s ClockSkew => not yet valid)
	[InlineData(95, false, typeof(SecurityTokenNotYetValidException))]
	public void ValidateToken_DeterministicFakeTimeClockSkewBoundaries_EnforcesExactExpiryAndNotBefore(
		int issuedOffsetSecondsFromNow,
		bool expectedValid,
		Type? expectedExceptionType)
	{
		var options = MakeJwtOptions(tokenLifetimeMinutes: 60);
		var fakeTime = new FakeTimeProvider(DateTimeOffset.UtcNow.AddSeconds(issuedOffsetSecondsFromNow));
		var service = new JwtTokenService(options, fakeTime);

		var rawToken = service.IssueToken("fam-001", "Jordan Rivera", "jordan@example.com", Roles.Family);
		var handler = new JwtSecurityTokenHandler();
		var parameters = JwtTokenService.CreateTokenValidationParameters(options);

		var action = () => handler.ValidateToken(rawToken, parameters, out _);

		if (expectedValid)
		{
			action.Should().NotThrow();
		}
		else
		{
			action.Should().Throw<SecurityTokenException>()
				.Where(ex => expectedExceptionType!.IsAssignableFrom(ex.GetType()));
		}
	}
}
