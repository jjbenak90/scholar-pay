using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;
using ScholarPay.Shared.Security;

namespace ScholarPay.Billing.Api.Hubs;

public sealed record PaymentStatusUpdate(
	string PaymentId,
	string EnrollmentId,
	int InstallmentNumber,
	string Status,
	DateTimeOffset UpdatedAtUtc,
	string? GatewayTransactionId = null,
	string? ErrorMessage = null);

public interface IPaymentStatusClient
{
	Task PaymentStatusChanged(PaymentStatusUpdate update);
}

[Authorize(Policy = AuthPolicies.FamilyOrAdmin)]
public sealed class PaymentStatusHub : Hub<IPaymentStatusClient>
{
	public const string HubPath = "/hubs/payments";
	public const string AdminGroupName = "admins";

	public static string GetPayerGroupName(string payerId) => $"payer:{payerId}";

	public override async Task OnConnectedAsync()
	{
		var userId = Context.User?.FindFirstValue(ClaimTypes.NameIdentifier);
		if (!string.IsNullOrWhiteSpace(userId))
		{
			await Groups.AddToGroupAsync(Context.ConnectionId, GetPayerGroupName(userId));
		}

		if (Context.User?.IsInRole(Roles.Admin) == true)
		{
			await Groups.AddToGroupAsync(Context.ConnectionId, AdminGroupName);
		}

		await base.OnConnectedAsync();
	}
}
