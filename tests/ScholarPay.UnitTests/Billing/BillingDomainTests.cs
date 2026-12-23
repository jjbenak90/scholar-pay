using FluentAssertions;
using ScholarPay.Billing.Api.Domain;
using ScholarPay.Shared.Contracts;
using Xunit;

namespace ScholarPay.UnitTests.Billing;

public sealed class BillingDomainTests
{
	private const long EvenTotalCents = 400_000;
	private const long NonDivisibleTotalCents = 100_000;
	private const int FourInstallments = 4;
	private const int ThreeInstallments = 3;
	private const int Sha256HexLength = 64;

	[Fact]
	public void GenerateSchedule_EvenlyDivisibleTotal_SplitsEquallyAcrossInstallments()
	{
		var firstDue = new DateTimeOffset(2026, 9, 1, 0, 0, 0, TimeSpan.Zero);
		var asOf = new DateTimeOffset(2026, 8, 15, 0, 0, 0, TimeSpan.Zero);

		var schedule = InstallmentScheduleCalculator.GenerateSchedule(
			EvenTotalCents,
			FourInstallments,
			firstDue,
			asOf);

		schedule.Should().HaveCount(FourInstallments);
		schedule.Sum(item => item.AmountCents).Should().Be(EvenTotalCents);
		schedule.Should().AllSatisfy(item => item.AmountCents.Should().Be(100_000));
		schedule.Select(item => item.InstallmentNumber).Should().ContainInOrder(1, 2, 3, 4);
		schedule.Should().AllSatisfy(item => item.Status.Should().Be(InstallmentStatuses.Upcoming));
	}

	[Fact]
	public void GenerateSchedule_NonDivisibleTotal_AbsorbsRemainderCentsOnFirstInstallment()
	{
		var firstDue = new DateTimeOffset(2026, 9, 1, 0, 0, 0, TimeSpan.Zero);
		var asOf = new DateTimeOffset(2026, 8, 15, 0, 0, 0, TimeSpan.Zero);

		var schedule = InstallmentScheduleCalculator.GenerateSchedule(
			NonDivisibleTotalCents,
			ThreeInstallments,
			firstDue,
			asOf);

		schedule.Select(item => item.AmountCents).Should().ContainInOrder(33_334L, 33_333L, 33_333L);
		schedule.Sum(item => item.AmountCents).Should().Be(NonDivisibleTotalCents);
	}

	[Fact]
	public void GenerateSchedule_PastAndFutureDueDates_MarksPastAsDueAndFutureAsUpcoming()
	{
		var firstDue = new DateTimeOffset(2026, 9, 1, 0, 0, 0, TimeSpan.Zero);
		var asOf = new DateTimeOffset(2026, 10, 1, 0, 0, 0, TimeSpan.Zero);

		var schedule = InstallmentScheduleCalculator.GenerateSchedule(
			EvenTotalCents,
			FourInstallments,
			firstDue,
			asOf);

		schedule[0].Status.Should().Be(InstallmentStatuses.Due);
		schedule[1].Status.Should().Be(InstallmentStatuses.Due);
		schedule[2].Status.Should().Be(InstallmentStatuses.Upcoming);
		schedule[3].Status.Should().Be(InstallmentStatuses.Upcoming);
	}

	[Theory]
	[InlineData(0, 4)]
	[InlineData(-500, 4)]
	[InlineData(100_000, 0)]
	[InlineData(100_000, 25)]
	public void GenerateSchedule_InvalidAmountOrCount_ThrowsArgumentOutOfRangeException(
		long totalAmountCents,
		int installmentCount)
	{
		var now = new DateTimeOffset(2026, 9, 1, 0, 0, 0, TimeSpan.Zero);

		var action = () => InstallmentScheduleCalculator.GenerateSchedule(
			totalAmountCents,
			installmentCount,
			now,
			now);

		action.Should().Throw<ArgumentOutOfRangeException>();
	}

	[Fact]
	public void ComputePaymentHash_IdenticalInputsWithWhitespaceOrCaseVariance_ReturnsSameSha256Hex()
	{
		var first = IdempotencyRequestHasher.ComputePaymentHash(
			"ENR-001",
			1,
			125_000,
			CurrencyCodes.Usd,
			"tok_card_demo4242");

		var second = IdempotencyRequestHasher.ComputePaymentHash(
			"  ENR-001  ",
			1,
			125_000,
			"usd",
			" tok_card_demo4242 ");

		first.Should().Be(second);
		first.Should().HaveLength(Sha256HexLength);
	}

	[Fact]
	public void ComputePaymentHash_DifferentPayloadFields_ReturnsDistinctHashes()
	{
		var baseline = IdempotencyRequestHasher.ComputePaymentHash(
			"ENR-001",
			1,
			125_000,
			CurrencyCodes.Usd,
			"tok_card_demo4242");

		var differentAmount = IdempotencyRequestHasher.ComputePaymentHash(
			"ENR-001",
			1,
			125_001,
			CurrencyCodes.Usd,
			"tok_card_demo4242");

		var differentInstallment = IdempotencyRequestHasher.ComputePaymentHash(
			"ENR-001",
			2,
			125_000,
			CurrencyCodes.Usd,
			"tok_card_demo4242");

		var differentToken = IdempotencyRequestHasher.ComputePaymentHash(
			"ENR-001",
			1,
			125_000,
			CurrencyCodes.Usd,
			"tok_ach_demo9911");

		baseline.Should().NotBe(differentAmount);
		baseline.Should().NotBe(differentInstallment);
		baseline.Should().NotBe(differentToken);
	}
}
