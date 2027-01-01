using ScholarPay.Billing.Api.Domain;

namespace ScholarPay.Billing.Api.Infrastructure;

public sealed record BillingSeedSnapshot(
	IReadOnlyList<Institution> Institutions,
	IReadOnlyList<PaymentPlanTemplate> PaymentPlans,
	IReadOnlyList<TokenizedPaymentMethod> PaymentMethods,
	IReadOnlyList<StudentEnrollment> Enrollments);
