using FluentAssertions;
using ScholarPay.Billing.Api.Domain;
using ScholarPay.Billing.Api.Infrastructure;
using ScholarPay.Shared.Security;
using Xunit;

namespace ScholarPay.UnitTests.Billing;

public sealed class BillingDemoSeederDataTests
{
	[Fact]
	public void BuildSeedData_ProducesValidK12AndHigherEdDataWithSafeTokensAndExactCents()
	{
		var asOf = new DateTimeOffset(2026, 12, 23, 12, 0, 0, TimeSpan.Zero);

		var snapshot = BillingDemoSeeder.BuildSeedData(asOf);

		snapshot.Institutions.Should().Contain(i => i.InstitutionType == InstitutionTypes.K12);
		snapshot.Institutions.Should().Contain(i => i.InstitutionType == InstitutionTypes.HigherEd);
		snapshot.PaymentPlans.Should().HaveCount(2);

		snapshot.PaymentMethods.Should().NotBeEmpty();
		snapshot.PaymentMethods.Should().AllSatisfy(method =>
		{
			PiiRedactor.IsSafePaymentToken(method.Token).Should().BeTrue();
			method.Last4.Should().HaveLength(4);
		});

		snapshot.Enrollments.Should().HaveCount(2);
		snapshot.Enrollments.Should().AllSatisfy(enrollment =>
		{
			enrollment.Installments.Sum(i => i.AmountCents).Should().Be(enrollment.TotalAmountCents);
			enrollment.Installments.Should().Contain(i => i.Status == InstallmentStatuses.Due);
		});

		snapshot.Enrollments.Should().Contain(e => e.AutopayEnabled);
	}
}
