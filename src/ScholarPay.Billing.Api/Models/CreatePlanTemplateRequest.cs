namespace ScholarPay.Billing.Api.Models;

public sealed record CreatePlanTemplateRequest(
	string InstitutionId,
	string Name,
	string Description,
	long TotalTuitionCents,
	long EnrollmentFeeCents,
	int InstallmentCount,
	bool AllowAutopay);

