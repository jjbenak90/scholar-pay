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

	/// <summary>
	/// Retrieves all saved tokenized payment methods for the resolved payer, ordered with the default method first and then newest first.
	/// </summary>
	/// <param name="cancellationToken">
	/// Cooperative cancellation token propagated to the MongoDB read query.
	/// </param>
	/// <returns>
	/// A read-only list of <see cref="TokenizedPaymentMethod"/> records containing only safe tokens (<c>tok_card_*</c> or <c>tok_ach_*</c>) and masked <c>Last4</c> digits.
	/// </returns>
	/// <response code="200">
	/// Returns the payer's saved tokenized payment methods sorted by <c>IsDefault</c> descending, then <c>AddedAtUtc</c> descending (empty list if none saved).
	/// </response>
	/// <response code="401">
	/// Missing, expired, or invalid bearer JWT.
	/// </response>
	/// <response code="403">
	/// Authenticated caller lacks a role permitted by the <c>FamilyOrAdmin</c> policy.
	/// </response>
	/// <response code="500">
	/// Unhandled persistence or infrastructure error, returned as RFC 7807 <see cref="ProblemDetails"/> with a correlated <c>traceId</c>.
	/// </response>
	/// <remarks>
	/// <para><strong>Authentication &amp; Payer Resolution:</strong> Requires the <c>FamilyOrAdmin</c> policy. <c>Family</c> callers query methods owned by their <see cref="ClaimTypes.NameIdentifier"/>; <c>Admin</c> callers are mapped to the seeded demo payer (<see cref="BillingDemoSeeder.DemoPayerId"/>) for support/demo inspection.</para>
	/// <para><strong>PCI Hygiene:</strong> Never stores or returns raw card PANs, CVVs, or bank account/routing numbers—only tokenized processor references and masked four-digit suffixes.</para>
	/// <para><strong>Idempotency &amp; Rate Limits:</strong> Safe, read-only, and idempotent with no database writes, broker events, or dedicated per-endpoint rate limits.</para>
	/// </remarks>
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

	/// <summary>
	/// Saves a new PCI-safe tokenized payment method for the resolved payer and optionally promotes it to the payer's sole default method.
	/// </summary>
	/// <param name="request">
	/// Creation payload specifying <c>MethodType</c> (case-sensitive <c>Card</c> or <c>ACH</c>), required <c>Brand</c>, processor <c>Token</c> matching the method type (<c>tok_card_*</c> for <c>Card</c>, <c>tok_ach_*</c> for <c>ACH</c>; raw PANs and bank numbers are rejected), <c>Last4</c> (exactly four ASCII digits), and <c>IsDefault</c>.
	/// </param>
	/// <param name="cancellationToken">
	/// Cooperative cancellation token propagated to MongoDB insert and optional default-flag demotion writes.
	/// </param>
	/// <returns>
	/// The persisted <see cref="TokenizedPaymentMethod"/> with a generated <c>PM-*</c> identifier and UTC creation timestamp.
	/// </returns>
	/// <response code="201">
	/// Payment method saved. Returns the created <see cref="TokenizedPaymentMethod"/> and a <c>Location</c> header pointing to <c>/api/payment-methods/{id}</c>.
	/// </response>
	/// <response code="400">
	/// Payload failed <see cref="BillingValidation.ValidatePaymentMethod"/> (invalid <c>MethodType</c>, blank <c>Brand</c>, unsafe or mismatched token prefix, or non-4-digit <c>Last4</c>).
	/// </response>
	/// <response code="401">
	/// Missing, expired, or invalid bearer JWT.
	/// </response>
	/// <response code="403">
	/// Authenticated caller lacks a role permitted by the <c>FamilyOrAdmin</c> policy.
	/// </response>
	/// <response code="409">
	/// A payment method with the same tokenized reference is already saved for this payer (MongoDB unique index duplicate key error <c>11000</c>).
	/// </response>
	/// <response code="413">
	/// Request body exceeds the global 1 MiB (<c>1,048,576</c>-byte) API hardening limit.
	/// </response>
	/// <response code="500">
	/// Unhandled persistence or infrastructure error, returned as RFC 7807 <see cref="ProblemDetails"/> with a correlated <c>traceId</c>.
	/// </response>
	/// <remarks>
	/// <para><strong>Authentication &amp; Payer Resolution:</strong> Requires <c>FamilyOrAdmin</c>. Saves under the caller's <see cref="ClaimTypes.NameIdentifier"/> for <c>Family</c> callers, or under <see cref="BillingDemoSeeder.DemoPayerId"/> when invoked by an <c>Admin</c> caller.</para>
	/// <para><strong>Default Promotion Side Effect:</strong> When <c>IsDefault</c> is <see langword="true"/>, a follow-up MongoDB <c>UpdateManyAsync</c> clears <c>IsDefault</c> on all other saved methods for the same payer. This demotion executes as a second write after the initial insert (outside a multi-document transaction).</para>
	/// <para><strong>Idempotency:</strong> Does not require an <c>Idempotency-Key</c> header; duplicate submissions with the same <c>(PayerId, Token)</c> are rejected with <c>409 Conflict</c> by MongoDB's unique index rather than returning the original <c>201</c> response.</para>
	/// <para><strong>Rate Limits &amp; Events:</strong> No per-endpoint rate limiter beyond the global 1 MiB request body cap. Emits no RabbitMQ events or SignalR notifications.</para>
	/// </remarks>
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

