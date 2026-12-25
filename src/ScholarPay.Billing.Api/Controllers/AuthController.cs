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

	/// <summary>
	/// Issues a signed HS256 demo JWT bearer token and resolved persona profile for either the seeded Family payer or the Operations Admin persona.
	/// </summary>
	/// <param name="request">
	/// Demo token request payload specifying the target <c>Role</c>.
	/// Required; trimmed of leading and trailing whitespace and matched case-sensitively against <c>Family</c> or <c>Admin</c>.
	/// </param>
	/// <returns>
	/// A <see cref="DemoTokenResponse"/> containing the signed bearer JWT and associated demo user metadata.
	/// </returns>
	/// <response code="200">
	/// Demo JWT successfully minted with HS256 signature, unique <c>jti</c>, <c>sub</c>/<c>nameid</c>/<c>name</c>/<c>email</c>/<c>role</c> claims, and default 480-minute lifetime.
	/// </response>
	/// <response code="400">
	/// The request body is missing, <c>Role</c> is blank, or <c>Role</c> is not an exact match for <c>Family</c> or <c>Admin</c>.
	/// </response>
	/// <response code="413">
	/// Rejected by the global API hardening middleware because the request body exceeds the 1 MiB (<c>1,048,576</c>-byte) limit.
	/// </response>
	/// <remarks>
	/// <para><strong>Authentication:</strong> Decorated with <c>[AllowAnonymous]</c> so unauthenticated clients can bootstrap a demo session for persona switching across Billing and Reconciliation APIs; do not expose unmodified in production.</para>
	/// <para><strong>Idempotency &amp; State:</strong> Stateless with no database writes or broker events, but non-identical across calls because each invocation generates a new <c>jti</c> and refreshed <c>nbf</c>/<c>exp</c> timestamps.</para>
	/// <para><strong>Rate Limits:</strong> No dedicated rate limiter is applied to this endpoint beyond the global 1 MiB body-size cap.</para>
	/// <para><strong>Observability &amp; PII:</strong> Writes an <c>Information</c> structured log entry with the email masked via <see cref="PiiRedactor.MaskEmail"/>; neither the raw email nor the signed JWT is logged.</para>
	/// </remarks>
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

