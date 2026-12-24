using FluentAssertions;
using ScholarPay.Billing.Api.Domain;
using ScholarPay.Shared.Contracts;
using Xunit;

namespace ScholarPay.UnitTests.Billing;

[Trait("Category", "Unit")]
public sealed class BillingDomainTests
{
	private const int Sha256HexLength = 64;

	public static TheoryData<string, long, int, DateTimeOffset, long[], DateTimeOffset[]> ScheduleGenerationCases() =>
		new()
		{
			// Evenly divisible split
			{
				"even-4-installments",
				400_000,
				4,
				new DateTimeOffset(2026, 9, 1, 0, 0, 0, TimeSpan.Zero),
				[100_000, 100_000, 100_000, 100_000],
				[
					new DateTimeOffset(2026, 9, 1, 0, 0, 0, TimeSpan.Zero),
					new DateTimeOffset(2026, 10, 1, 0, 0, 0, TimeSpan.Zero),
					new DateTimeOffset(2026, 11, 1, 0, 0, 0, TimeSpan.Zero),
					new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero),
				]
			},
			// Single-cent remainder (100_000 / 3)
			{
				"single-cent-remainder",
				100_000,
				3,
				new DateTimeOffset(2026, 9, 1, 0, 0, 0, TimeSpan.Zero),
				[33_334, 33_333, 33_333],
				[
					new DateTimeOffset(2026, 9, 1, 0, 0, 0, TimeSpan.Zero),
					new DateTimeOffset(2026, 10, 1, 0, 0, 0, TimeSpan.Zero),
					new DateTimeOffset(2026, 11, 1, 0, 0, 0, TimeSpan.Zero),
				]
			},
			// Multi-cent remainder fairly distributed (max - min <= 1 cent!)
			{
				"fair-spread-100-by-12",
				100,
				12,
				new DateTimeOffset(2026, 1, 15, 0, 0, 0, TimeSpan.Zero),
				[9, 9, 9, 9, 8, 8, 8, 8, 8, 8, 8, 8],
				Enumerable.Range(0, 12).Select(m => new DateTimeOffset(2026, 1, 15, 0, 0, 0, TimeSpan.Zero).AddMonths(m)).ToArray()
			},
			// Minimum boundary: 1 cent, 1 installment
			{
				"min-1-cent-1-installment",
				1,
				1,
				new DateTimeOffset(2026, 9, 1, 0, 0, 0, TimeSpan.Zero),
				[1],
				[new DateTimeOffset(2026, 9, 1, 0, 0, 0, TimeSpan.Zero)]
			},
			// Maximum count boundary: 24 cents, 24 installments
			{
				"max-24-installments-exact-1-cent-each",
				24,
				24,
				new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero),
				Enumerable.Repeat(1L, 24).ToArray(),
				Enumerable.Range(0, 24).Select(m => new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero).AddMonths(m)).ToArray()
			},
			// Prime count (7 installments)
			{
				"prime-7-installments",
				1_000,
				7,
				new DateTimeOffset(2026, 5, 10, 0, 0, 0, TimeSpan.Zero),
				[143, 143, 143, 143, 143, 143, 142],
				Enumerable.Range(0, 7).Select(m => new DateTimeOffset(2026, 5, 10, 0, 0, 0, TimeSpan.Zero).AddMonths(m)).ToArray()
			},
			// Non-leap year month-end rollover (2027-01-31 -> 2027-02-28 -> 2027-03-31)
			{
				"non-leap-month-end-rollover",
				300,
				3,
				new DateTimeOffset(2027, 1, 31, 0, 0, 0, TimeSpan.Zero),
				[100, 100, 100],
				[
					new DateTimeOffset(2027, 1, 31, 0, 0, 0, TimeSpan.Zero),
					new DateTimeOffset(2027, 2, 28, 0, 0, 0, TimeSpan.Zero),
					new DateTimeOffset(2027, 3, 31, 0, 0, 0, TimeSpan.Zero),
				]
			},
			// Leap-year month-end rollover (2028-01-31 -> 2028-02-29 -> 2028-03-31)
			{
				"leap-year-month-end-rollover",
				300,
				3,
				new DateTimeOffset(2028, 1, 31, 0, 0, 0, TimeSpan.Zero),
				[100, 100, 100],
				[
					new DateTimeOffset(2028, 1, 31, 0, 0, 0, TimeSpan.Zero),
					new DateTimeOffset(2028, 2, 29, 0, 0, 0, TimeSpan.Zero),
					new DateTimeOffset(2028, 3, 31, 0, 0, 0, TimeSpan.Zero),
				]
			},
		};

	[Theory]
	[MemberData(nameof(ScheduleGenerationCases))]
	public void GenerateSchedule_ValidInputs_ProducesExactFairAmountsAndDates(
		string scenarioName,
		long totalAmountCents,
		int installmentCount,
		DateTimeOffset firstDueUtc,
		long[] expectedAmountsCents,
		DateTimeOffset[] expectedDueDatesUtc)
	{
		var asOfUtc = firstDueUtc.AddDays(-10);

		var schedule = InstallmentScheduleCalculator.GenerateSchedule(
			totalAmountCents,
			installmentCount,
			firstDueUtc,
			asOfUtc);

		schedule.Should().HaveCount(installmentCount, scenarioName);
		schedule.Sum(i => i.AmountCents).Should().Be(totalAmountCents, scenarioName);
		schedule.Select(i => i.AmountCents).Should().ContainInOrder(expectedAmountsCents);
		schedule.Select(i => i.DueDateUtc).Should().ContainInOrder(expectedDueDatesUtc);
		schedule.Select(i => i.InstallmentNumber).Should().ContainInOrder(Enumerable.Range(1, installmentCount));
		(schedule.Max(i => i.AmountCents) - schedule.Min(i => i.AmountCents)).Should().BeLessThanOrEqualTo(1);
	}

	public static TheoryData<DateTimeOffset, DateTimeOffset, string> InitialStatusBoundaryCases()
	{
		var referenceUtc = new DateTimeOffset(2026, 10, 1, 12, 0, 0, TimeSpan.Zero);
		return new TheoryData<DateTimeOffset, DateTimeOffset, string>
		{
			{ referenceUtc.AddDays(-5), referenceUtc, InstallmentStatuses.Due },
			{ referenceUtc.AddTicks(-1), referenceUtc, InstallmentStatuses.Due },
			{ referenceUtc, referenceUtc, InstallmentStatuses.Due }, // exact tick equality => Due
			{ referenceUtc.AddTicks(1), referenceUtc, InstallmentStatuses.Upcoming }, // 1 tick later => Upcoming
			{ referenceUtc.AddDays(5), referenceUtc, InstallmentStatuses.Upcoming },
		};
	}

	[Theory]
	[MemberData(nameof(InitialStatusBoundaryCases))]
	public void GenerateSchedule_DueDateVsAsOfTickBoundaries_ResolvesExactInitialStatus(
		DateTimeOffset dueDateUtc,
		DateTimeOffset asOfUtc,
		string expectedStatus)
	{
		var schedule = InstallmentScheduleCalculator.GenerateSchedule(10_000, 1, dueDateUtc, asOfUtc);

		schedule.Should().ContainSingle().Which.Status.Should().Be(expectedStatus);
	}

	[Theory]
	// Non-positive totals
	[InlineData(0, 1)]
	[InlineData(-1, 1)]
	[InlineData(-500, 4)]
	[InlineData(long.MinValue, 4)]
	// Out-of-range installment counts
	[InlineData(100_000, 0)]
	[InlineData(100_000, -1)]
	[InlineData(100_000, 25)]
	[InlineData(100_000, int.MaxValue)]
	// Total < installmentCount (would create $0.00 installments -> forbidden!)
	[InlineData(1, 2)]
	[InlineData(1, 4)]
	[InlineData(3, 4)]
	[InlineData(23, 24)]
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

	[Theory]
	[InlineData("ENR-001", "  ENR-001  ", CurrencyCodes.Usd, "usd", "tok_card_demo4242", " tok_card_demo4242 ")]
	[InlineData("ENR-002", "\tENR-002\n", "CAD", "  cAd  ", "tok_ach_demo9911", "  tok_ach_demo9911")]
	public void ComputePaymentHash_WhitespaceOrCurrencyCaseVariance_ReturnsIdenticalSha256Hex(
		string enrollmentA,
		string enrollmentB,
		string currencyA,
		string currencyB,
		string tokenA,
		string tokenB)
	{
		var first = IdempotencyRequestHasher.ComputePaymentHash(enrollmentA, 1, 125_000, currencyA, tokenA);
		var second = IdempotencyRequestHasher.ComputePaymentHash(enrollmentB, 1, 125_000, currencyB, tokenB);

		first.Should().Be(second);
		first.Should().HaveLength(Sha256HexLength);
		first.Should().MatchRegex("^[0-9a-f]{64}$");
	}

	[Theory]
	// Single-field differences across all 5 parameters
	[InlineData("ENR-001", 1, 125_000, "USD", "tok_card_demo4242", "ENR-002", 1, 125_000, "USD", "tok_card_demo4242")]
	[InlineData("ENR-001", 1, 125_000, "USD", "tok_card_demo4242", "ENR-001", 2, 125_000, "USD", "tok_card_demo4242")]
	[InlineData("ENR-001", 1, 125_000, "USD", "tok_card_demo4242", "ENR-001", 1, 125_001, "USD", "tok_card_demo4242")]
	[InlineData("ENR-001", 1, 125_000, "USD", "tok_card_demo4242", "ENR-001", 1, 125_000, "CAD", "tok_card_demo4242")]
	[InlineData("ENR-001", 1, 125_000, "USD", "tok_card_demo4242", "ENR-001", 1, 125_000, "USD", "tok_ach_demo9911")]
	// Delimiter-injection immunity (embedded '|' cannot forge collisions with length-prefixed framing!)
	[InlineData("ENR-1|2", 3, 100, "USD", "tok_card_demo4242", "ENR-1", 2, 3100, "USD", "tok_card_demo4242")]
	[InlineData("ENR-1", 1, 100, "USD|tok_card_a", "tok_card_b", "ENR-1", 1, 100, "USD", "tok_card_a|tok_card_b")]
	public void ComputePaymentHash_DistinctOrDelimiterInjectedInputs_ReturnsDistinctHashes(
		string enrollmentA,
		int installmentA,
		long amountA,
		string currencyA,
		string tokenA,
		string enrollmentB,
		int installmentB,
		long amountB,
		string currencyB,
		string tokenB)
	{
		var hashA = IdempotencyRequestHasher.ComputePaymentHash(enrollmentA, installmentA, amountA, currencyA, tokenA);
		var hashB = IdempotencyRequestHasher.ComputePaymentHash(enrollmentB, installmentB, amountB, currencyB, tokenB);

		hashA.Should().NotBe(hashB);
	}

	[Theory]
	[InlineData(null, "USD", "tok_card_demo4242")]
	[InlineData("", "USD", "tok_card_demo4242")]
	[InlineData("   ", "USD", "tok_card_demo4242")]
	[InlineData("ENR-001", null, "tok_card_demo4242")]
	[InlineData("ENR-001", "", "tok_card_demo4242")]
	[InlineData("ENR-001", "   ", "tok_card_demo4242")]
	[InlineData("ENR-001", "USD", null)]
	[InlineData("ENR-001", "USD", "")]
	[InlineData("ENR-001", "USD", "   ")]
	public void ComputePaymentHash_NullOrWhitespaceStrings_ThrowsArgumentException(
		string? enrollmentId,
		string? currency,
		string? token)
	{
		var action = () => IdempotencyRequestHasher.ComputePaymentHash(
			enrollmentId!,
			1,
			10_000,
			currency!,
			token!);

		action.Should().Throw<ArgumentException>();
	}
}
