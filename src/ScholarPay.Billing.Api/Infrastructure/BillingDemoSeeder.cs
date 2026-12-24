using Microsoft.Extensions.Logging;
using MongoDB.Driver;
using ScholarPay.Billing.Api.Domain;
using ScholarPay.Shared.Contracts;

namespace ScholarPay.Billing.Api.Infrastructure;

public sealed record BillingSeedSnapshot(
	IReadOnlyList<Institution> Institutions,
	IReadOnlyList<PaymentPlanTemplate> PaymentPlans,
	IReadOnlyList<TokenizedPaymentMethod> PaymentMethods,
	IReadOnlyList<StudentEnrollment> Enrollments);

public sealed class BillingDemoSeeder(
	BillingMongoContext mongoContext,
	ILogger<BillingDemoSeeder> logger)
{
	public const string DemoPayerId = "fam-001";
	public const string DemoPayerName = "Jordan Rivera";
	public const string DemoPayerEmail = "jordan.rivera@example.com";

	public const string LincolnInstitutionId = $"{IdPrefixes.Institution}K12-LINCOLN";
	public const string HeartlandInstitutionId = $"{IdPrefixes.Institution}HED-HEARTLAND";
	public const string K12PlanId = $"{IdPrefixes.Plan}K12-ANNUAL";
	public const string HigherEdPlanId = $"{IdPrefixes.Plan}HED-SEMESTER";
	public const string K12EnrollmentId = $"{IdPrefixes.Enrollment}001";
	public const string HigherEdEnrollmentId = $"{IdPrefixes.Enrollment}002";

	public const string DefaultCardToken = "tok_card_demo4242";
	public const string BackupAchToken = "tok_ach_demo9911";

	private const long K12TuitionCents = 840_000;
	private const long K12EnrollmentFeeCents = 4_500;
	private const int K12InstallmentCount = 10;

	private const long HigherEdTuitionCents = 625_000;
	private const long HigherEdEnrollmentFeeCents = 3_500;
	private const int HigherEdInstallmentCount = 4;

	private const int DuplicateKeyMongoErrorCode = 11000;
	private const int FirstDueDaysOffset = -5;

	public static BillingSeedSnapshot BuildSeedData(DateTimeOffset asOfUtc)
	{
		Institution[] institutions =
		[
			new(
				Id: LincolnInstitutionId,
				Name: "Lincoln Prep Academy",
				InstitutionType: InstitutionTypes.K12,
				TermLabel: "2026-2027 Academic Year"),
			new(
				Id: HeartlandInstitutionId,
				Name: "Heartland State University",
				InstitutionType: InstitutionTypes.HigherEd,
				TermLabel: "Fall 2026 Semester"),
		];

		PaymentPlanTemplate[] plans =
		[
			new(
				Id: K12PlanId,
				InstitutionId: LincolnInstitutionId,
				Name: "10-Month K-12 Tuition Plan",
				Description: "Monthly automatic or manual installments across the academic year.",
				TotalTuitionCents: K12TuitionCents,
				EnrollmentFeeCents: K12EnrollmentFeeCents,
				InstallmentCount: K12InstallmentCount,
				Currency: CurrencyCodes.Usd,
				AllowAutopay: true,
				CreatedAtUtc: asOfUtc),
			new(
				Id: HigherEdPlanId,
				InstitutionId: HeartlandInstitutionId,
				Name: "4-Installment Semester Plan",
				Description: "Interest-free semester split for undergraduate tuition and campus fees.",
				TotalTuitionCents: HigherEdTuitionCents,
				EnrollmentFeeCents: HigherEdEnrollmentFeeCents,
				InstallmentCount: HigherEdInstallmentCount,
				Currency: CurrencyCodes.Usd,
				AllowAutopay: true,
				CreatedAtUtc: asOfUtc),
		];

		TokenizedPaymentMethod[] paymentMethods =
		[
			new(
				Id: "PM-001",
				PayerId: DemoPayerId,
				MethodType: PaymentMethodTypes.Card,
				Brand: "Visa",
				Token: DefaultCardToken,
				Last4: "4242",
				IsDefault: true,
				AddedAtUtc: asOfUtc),
			new(
				Id: "PM-002",
				PayerId: DemoPayerId,
				MethodType: PaymentMethodTypes.Ach,
				Brand: "Heartland Checking",
				Token: BackupAchToken,
				Last4: "9911",
				IsDefault: false,
				AddedAtUtc: asOfUtc),
		];

		var firstDueUtc = asOfUtc.AddDays(FirstDueDaysOffset);
		var k12TotalCents = K12TuitionCents + K12EnrollmentFeeCents;
		var higherEdTotalCents = HigherEdTuitionCents + HigherEdEnrollmentFeeCents;

		StudentEnrollment[] enrollments =
		[
			new(
				Id: K12EnrollmentId,
				InstitutionId: LincolnInstitutionId,
				PlanTemplateId: K12PlanId,
				StudentName: "Maya Rivera",
				PayerId: DemoPayerId,
				PayerName: DemoPayerName,
				PayerEmail: DemoPayerEmail,
				TotalAmountCents: k12TotalCents,
				Currency: CurrencyCodes.Usd,
				AutopayEnabled: true,
				DefaultPaymentMethodToken: DefaultCardToken,
				Installments: InstallmentScheduleCalculator.GenerateSchedule(
					k12TotalCents,
					K12InstallmentCount,
					firstDueUtc,
					asOfUtc),
				EnrolledAtUtc: asOfUtc),
			new(
				Id: HigherEdEnrollmentId,
				InstitutionId: HeartlandInstitutionId,
				PlanTemplateId: HigherEdPlanId,
				StudentName: "Ethan Rivera",
				PayerId: DemoPayerId,
				PayerName: DemoPayerName,
				PayerEmail: DemoPayerEmail,
				TotalAmountCents: higherEdTotalCents,
				Currency: CurrencyCodes.Usd,
				AutopayEnabled: false,
				DefaultPaymentMethodToken: BackupAchToken,
				Installments: InstallmentScheduleCalculator.GenerateSchedule(
					higherEdTotalCents,
					HigherEdInstallmentCount,
					firstDueUtc,
					asOfUtc),
				EnrolledAtUtc: asOfUtc),
		];

		return new BillingSeedSnapshot(institutions, plans, paymentMethods, enrollments);
	}

	public async Task SeedAsync(CancellationToken cancellationToken = default)
	{
		var existingCount = await mongoContext.Institutions.CountDocumentsAsync(
			FilterDefinition<Institution>.Empty,
			cancellationToken: cancellationToken);

		if (existingCount > 0)
		{
			BillingInfraLog.DemoDataAlreadySeeded(logger, existingCount);
			return;
		}

		var snapshot = BuildSeedData(DateTimeOffset.UtcNow);
		var unorderedOptions = new InsertManyOptions { IsOrdered = false };

		try
		{
			await mongoContext.Institutions.InsertManyAsync(snapshot.Institutions, unorderedOptions, cancellationToken);
			await mongoContext.PaymentPlans.InsertManyAsync(snapshot.PaymentPlans, unorderedOptions, cancellationToken);
			await mongoContext.PaymentMethods.InsertManyAsync(snapshot.PaymentMethods, unorderedOptions, cancellationToken);
			await mongoContext.Enrollments.InsertManyAsync(snapshot.Enrollments, unorderedOptions, cancellationToken);

			BillingInfraLog.DemoDataSeeded(
				logger,
				snapshot.Institutions.Count,
				snapshot.PaymentPlans.Count,
				snapshot.Enrollments.Count);
		}
		catch (MongoBulkWriteException ex) when (ex.WriteErrors.All(e => e.Code == DuplicateKeyMongoErrorCode))
		{
			var currentCount = await mongoContext.Institutions.CountDocumentsAsync(
				FilterDefinition<Institution>.Empty,
				cancellationToken: cancellationToken);
			BillingInfraLog.DemoDataAlreadySeeded(logger, currentCount);
		}
		catch (MongoWriteException ex) when (ex.WriteError?.Code == DuplicateKeyMongoErrorCode)
		{
			var currentCount = await mongoContext.Institutions.CountDocumentsAsync(
				FilterDefinition<Institution>.Empty,
				cancellationToken: cancellationToken);
			BillingInfraLog.DemoDataAlreadySeeded(logger, currentCount);
		}
	}
}
