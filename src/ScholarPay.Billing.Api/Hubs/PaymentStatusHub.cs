using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;
using ScholarPay.Billing.Api.Hubs.Abstractions;
using ScholarPay.Shared.Security;

namespace ScholarPay.Billing.Api.Hubs;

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
