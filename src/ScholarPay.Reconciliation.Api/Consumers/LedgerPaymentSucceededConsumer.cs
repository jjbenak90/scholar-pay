using MassTransit;
using Microsoft.Extensions.Logging;
using MongoDB.Driver;
using ScholarPay.Reconciliation.Api.Domain;
using ScholarPay.Reconciliation.Api.Infrastructure;
using ScholarPay.Shared.Contracts;

namespace ScholarPay.Reconciliation.Api.Consumers;

public sealed class LedgerPaymentSucceededConsumer(
	ReconciliationMongoContext mongoContext,
	ILogger<LedgerPaymentSucceededConsumer> logger) : IConsumer<PaymentSucceeded>
{
	public async Task Consume(ConsumeContext<PaymentSucceeded> context)
	{
		var message = context.Message;
		var cancellationToken = context.CancellationToken;

		var entry = new LedgerEntry(
			PaymentId: message.PaymentId,
			EnrollmentId: message.EnrollmentId,
			InstallmentNumber: message.InstallmentNumber,
			InstitutionId: message.InstitutionId,
			ExpectedAmountCents: message.AmountCents,
			Currency: message.Currency,
			Status: LedgerEntryStatuses.Succeeded,
			GatewayTransactionId: message.GatewayTransactionId,
			ErrorCode: null,
			ErrorMessage: null,
			MovedToDlq: false,
			TraceId: message.TraceId,
			RecordedAtUtc: message.ProcessedAtUtc);

		await mongoContext.LedgerEntries.ReplaceOneAsync(
			e => e.PaymentId == entry.PaymentId,
			entry,
			new ReplaceOptions { IsUpsert = true },
			cancellationToken);

		LedgerPaymentSucceededConsumerLog.LedgerSucceededRecorded(
			logger,
			entry.PaymentId,
			entry.ExpectedAmountCents,
			entry.GatewayTransactionId ?? string.Empty);
	}
}

internal static partial class LedgerPaymentSucceededConsumerLog
{
	[LoggerMessage(
		Level = LogLevel.Information,
		Message = "Recorded Succeeded ledger entry for payment {PaymentId} ({AmountCents} cents, gateway tx {GatewayTransactionId}).")]
	public static partial void LedgerSucceededRecorded(
		ILogger logger,
		string paymentId,
		long amountCents,
		string gatewayTransactionId);
}
