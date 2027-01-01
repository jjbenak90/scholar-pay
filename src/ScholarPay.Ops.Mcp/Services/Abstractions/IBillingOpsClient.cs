using ScholarPay.Ops.Mcp.Domain;

namespace ScholarPay.Ops.Mcp.Services.Abstractions;

public interface IBillingOpsClient
{
	Task<IReadOnlyList<EnrollmentDto>> GetEnrollmentsAsync(CancellationToken cancellationToken = default);

	Task<IReadOnlyList<PaymentRecordDto>> GetPaymentsAsync(
		string? enrollmentId = null,
		CancellationToken cancellationToken = default);

	Task<PaymentRecordDto?> GetPaymentByIdAsync(
		string paymentId,
		CancellationToken cancellationToken = default);
}
