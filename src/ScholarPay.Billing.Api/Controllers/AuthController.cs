using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ScholarPay.Billing.Api.Infrastructure;
using ScholarPay.Billing.Api.Models;
using ScholarPay.Shared.Security;

namespace ScholarPay.Billing.Api.Controllers;

[ApiController]
[AllowAnonymous]
[Route("api/auth")]
public sealed class AuthController(
	JwtTokenService tokenService,
	ILogger<AuthController> logger) : ControllerBase
{
	private const string AdminUserId = "adm-001";
	private const string AdminDisplayName = "Alex Chen";
	private const string AdminEmail = "alex.chen@scholarpay.edu";

	[HttpPost("demo-token")]
	[ProducesResponseType<DemoTokenResponse>(StatusCodes.Status200OK)]
	[ProducesResponseType(StatusCodes.Status400BadRequest)]
	public ActionResult<DemoTokenResponse> IssueDemoToken([FromBody] DemoTokenRequest request)
	{
		if (request is null || string.IsNullOrWhiteSpace(request.Role))
		{
			return BadRequest(new { error = "Role is required ('Family' or 'Admin')." });
		}

		var normalizedRole = request.Role.Trim();
		(string UserId, string DisplayName, string Email, string Role)? persona = normalizedRole switch
		{
			Roles.Family => (
				BillingDemoSeeder.DemoPayerId,
				BillingDemoSeeder.DemoPayerName,
				BillingDemoSeeder.DemoPayerEmail,
				Roles.Family),
			Roles.Admin => (AdminUserId, AdminDisplayName, AdminEmail, Roles.Admin),
			_ => null,
		};

		if (persona is null)
		{
			return BadRequest(new
			{
				error = $"Unsupported role '{normalizedRole}'. Use '{Roles.Family}' or '{Roles.Admin}'.",
			});
		}

		var resolved = persona.Value;
		var jwt = tokenService.IssueToken(resolved.UserId, resolved.DisplayName, resolved.Email, resolved.Role);

		if (logger.IsEnabled(LogLevel.Information))
		{
			var maskedEmail = PiiRedactor.MaskEmail(resolved.Email);
			AuthControllerLog.DemoTokenIssued(logger, resolved.Role, maskedEmail);
		}

		return Ok(new DemoTokenResponse(
			Token: jwt,
			Role: resolved.Role,
			UserId: resolved.UserId,
			DisplayName: resolved.DisplayName,
			Email: resolved.Email));
	}
}

internal static partial class AuthControllerLog
{
	[LoggerMessage(Level = LogLevel.Information, Message = "Issued demo JWT for role {Role} ({MaskedEmail}).")]
	public static partial void DemoTokenIssued(ILogger logger, string role, string maskedEmail);
}

