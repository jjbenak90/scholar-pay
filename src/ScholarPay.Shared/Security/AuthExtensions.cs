using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace ScholarPay.Shared.Security;

public static class AuthExtensions
{
	private const string SignalRHubPathPrefix = "/hubs";
	private const string SignalRAccessTokenQueryKey = "access_token";

	public static IServiceCollection AddScholarPayAuth(
		this IServiceCollection services,
		IConfiguration configuration)
	{
		ArgumentNullException.ThrowIfNull(services);
		ArgumentNullException.ThrowIfNull(configuration);

		var bound = configuration.GetSection(JwtOptions.SectionName).Get<JwtOptions>() ?? new JwtOptions();
		var envSigningKey = configuration["JWT_SIGNING_KEY"];
		var jwtOptions = string.IsNullOrWhiteSpace(envSigningKey)
			? bound
			: new JwtOptions
			{
				Issuer = bound.Issuer,
				Audience = bound.Audience,
				SigningKey = envSigningKey,
				TokenLifetimeMinutes = bound.TokenLifetimeMinutes,
			};

		var tokenService = new JwtTokenService(jwtOptions);
		services.AddSingleton(jwtOptions);
		services.AddSingleton(tokenService);

		services
			.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
			.AddJwtBearer(options =>
			{
				options.TokenValidationParameters = JwtTokenService.CreateTokenValidationParameters(jwtOptions);
				options.Events = new JwtBearerEvents
				{
					OnMessageReceived = context =>
					{
						var accessToken = context.Request.Query[SignalRAccessTokenQueryKey];
						var path = context.HttpContext.Request.Path;
						if (!string.IsNullOrEmpty(accessToken)
							&& path.StartsWithSegments(SignalRHubPathPrefix, StringComparison.OrdinalIgnoreCase))
						{
							context.Token = accessToken;
						}

						return Task.CompletedTask;
					},
				};
			});

		services
			.AddAuthorizationBuilder()
			.AddPolicy(AuthPolicies.FamilyOrAdmin, policy => policy.RequireRole(Roles.Family, Roles.Admin))
			.AddPolicy(AuthPolicies.AdminOnly, policy => policy.RequireRole(Roles.Admin));

		return services;
	}
}
