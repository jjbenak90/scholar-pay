using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using MongoDB.Driver;
using ScholarPay.Billing.Api.Domain;
using ScholarPay.Billing.Api.Infrastructure;
using ScholarPay.Billing.Api.Models;
using ScholarPay.Shared.Security;

namespace ScholarPay.Billing.Api.Controllers;

[ApiController]
[Authorize(Policy = AuthPolicies.FamilyOrAdmin)]
[Route("api/payment-methods")]
public sealed class PaymentMethodsController(BillingMongoContext mongoContext) : ControllerBase
{
	private const int DuplicateKeyMongoErrorCode = 11000;
	private const int ShortIdLength = 8;

	[HttpGet]
	[ProducesResponseType<IReadOnlyList<TokenizedPaymentMethod>>(StatusCodes.Status200OK)]
	public async Task<ActionResult<IReadOnlyList<TokenizedPaymentMethod>>> GetPaymentMethodsAsync(
		CancellationToken cancellationToken = default)
	{
		var payerId = ResolvePayerId();

		var methods = await mongoContext.PaymentMethods
			.Find(m => m.PayerId == payerId)
			.SortByDescending(m => m.IsDefault)
			.ThenByDescending(m => m.AddedAtUtc)
			.ToListAsync(cancellationToken);

		return Ok(methods);
	}

	[HttpPost]
	[ProducesResponseType<TokenizedPaymentMethod>(StatusCodes.Status201Created)]
	[ProducesResponseType(StatusCodes.Status400BadRequest)]
	[ProducesResponseType(StatusCodes.Status409Conflict)]
	public async Task<ActionResult<TokenizedPaymentMethod>> CreatePaymentMethodAsync(
		[FromBody] CreatePaymentMethodRequest request,
		CancellationToken cancellationToken = default)
	{
		var validation = BillingValidation.ValidatePaymentMethod(
			request.MethodType,
			request.Brand,
			request.Token,
			request.Last4);

		if (!validation.IsValid)
		{
			return BadRequest(new { error = validation.ErrorMessage });
		}

		var payerId = ResolvePayerId();
		var method = new TokenizedPaymentMethod(
			Id: $"PM-{Guid.NewGuid().ToString("N")[..ShortIdLength].ToUpperInvariant()}",
			PayerId: payerId,
			MethodType: request.MethodType.Trim(),
			Brand: request.Brand.Trim(),
			Token: request.Token.Trim(),
			Last4: request.Last4.Trim(),
			IsDefault: request.IsDefault,
			AddedAtUtc: DateTimeOffset.UtcNow);

		try
		{
			await mongoContext.PaymentMethods.InsertOneAsync(method, cancellationToken: cancellationToken);
		}
		catch (MongoWriteException ex) when (ex.WriteError?.Code == DuplicateKeyMongoErrorCode)
		{
			return Conflict(new { error = "This tokenized payment method is already saved for the payer." });
		}

		if (method.IsDefault)
		{
			await mongoContext.PaymentMethods.UpdateManyAsync(
				m => m.PayerId == payerId && m.Id != method.Id && m.IsDefault,
				Builders<TokenizedPaymentMethod>.Update.Set(m => m.IsDefault, false),
				cancellationToken: cancellationToken);
		}

		return Created($"/api/payment-methods/{method.Id}", method);
	}

	private string ResolvePayerId()
	{
		if (User.IsInRole(Roles.Admin))
		{
			return BillingDemoSeeder.DemoPayerId;
		}

		return User.FindFirstValue(ClaimTypes.NameIdentifier) ?? BillingDemoSeeder.DemoPayerId;
	}
}

