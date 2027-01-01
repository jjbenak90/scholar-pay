using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using Microsoft.IdentityModel.Tokens;

namespace ScholarPay.Shared.Security;

public sealed class JwtTokenService
{
	private readonly JwtOptions _options;
	private readonly SymmetricSecurityKey _signingKey;
	private readonly TimeProvider _timeProvider;

	public JwtTokenService(JwtOptions options, TimeProvider? timeProvider = null)
	{
		ArgumentNullException.ThrowIfNull(options);
		ArgumentException.ThrowIfNullOrWhiteSpace(options.Issuer);
		ArgumentException.ThrowIfNullOrWhiteSpace(options.Audience);
		ArgumentException.ThrowIfNullOrWhiteSpace(options.SigningKey);

		var keyBytes = Encoding.UTF8.GetBytes(options.SigningKey);
		if (keyBytes.Length < JwtOptions.MinSigningKeyBytes)
		{
			throw new ArgumentException(
				$"JWT signing key must be at least {JwtOptions.MinSigningKeyBytes} UTF-8 bytes for HS256.",
				nameof(options));
		}

		if (options.TokenLifetimeMinutes <= 0)
		{
			throw new ArgumentOutOfRangeException(
				nameof(options),
				"TokenLifetimeMinutes must be greater than zero.");
		}

		_options = options;
		_signingKey = new SymmetricSecurityKey(keyBytes);
		_timeProvider = timeProvider ?? TimeProvider.System;
	}

	public string IssueToken(string userId, string displayName, string email, string role)
	{
		ArgumentException.ThrowIfNullOrWhiteSpace(userId);
		ArgumentException.ThrowIfNullOrWhiteSpace(displayName);
		ArgumentException.ThrowIfNullOrWhiteSpace(email);
		ArgumentException.ThrowIfNullOrWhiteSpace(role);

		if (!string.Equals(role, Roles.Family, StringComparison.Ordinal)
			&& !string.Equals(role, Roles.Admin, StringComparison.Ordinal))
		{
			throw new ArgumentException($"Unsupported role '{role}'.", nameof(role));
		}

		var credentials = new SigningCredentials(_signingKey, SecurityAlgorithms.HmacSha256);
		var nowUtc = _timeProvider.GetUtcNow().UtcDateTime;

		Claim[] claims =
		[
			new(JwtRegisteredClaimNames.Sub, userId),
			new(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString("N")),
			new(ClaimTypes.NameIdentifier, userId),
			new(ClaimTypes.Name, displayName),
			new(ClaimTypes.Email, email),
			new(ClaimTypes.Role, role),
		];

		var token = new JwtSecurityToken(
			issuer: _options.Issuer,
			audience: _options.Audience,
			claims: claims,
			notBefore: nowUtc.AddMinutes(-JwtOptions.NotBeforeOffsetMinutes),
			expires: nowUtc.AddMinutes(_options.TokenLifetimeMinutes),
			signingCredentials: credentials);

		return new JwtSecurityTokenHandler().WriteToken(token);
	}

	public static TokenValidationParameters CreateTokenValidationParameters(JwtOptions options)
	{
		ArgumentNullException.ThrowIfNull(options);
		var keyBytes = Encoding.UTF8.GetBytes(options.SigningKey);

		return new TokenValidationParameters
		{
			ValidateIssuer = true,
			ValidIssuer = options.Issuer,
			ValidateAudience = true,
			ValidAudience = options.Audience,
			ValidateIssuerSigningKey = true,
			IssuerSigningKey = new SymmetricSecurityKey(keyBytes),
			ValidAlgorithms = [SecurityAlgorithms.HmacSha256],
			ValidateLifetime = true,
			ClockSkew = TimeSpan.FromSeconds(JwtOptions.ClockSkewSeconds),
			RoleClaimType = ClaimTypes.Role,
			NameClaimType = ClaimTypes.Name,
		};
	}
}
