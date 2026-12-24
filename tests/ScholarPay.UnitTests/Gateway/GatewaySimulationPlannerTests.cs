using FluentAssertions;
using ScholarPay.Gateway.Mock.Domain;
using ScholarPay.Shared.Chaos;
using Xunit;

namespace ScholarPay.UnitTests.Gateway;

[Trait("Category", "Unit")]
public sealed class GatewaySimulationPlannerTests
{
	private const long SampleAmountCents = 84_450;

	public static TheoryData<string, long, ChaosSettings, int, bool, int, bool, int, long> SimulationPlanCases() =>
		new()
		{
			// Default happy path at min & max roll bounds
			{ "default-roll-0", SampleAmountCents, new ChaosSettings(), 0, false, 0, true, 1, SampleAmountCents },
			{ "default-roll-99", SampleAmountCents, new ChaosSettings(), 99, false, 0, true, 1, SampleAmountCents },

			// Failure rate boundaries (strictly < failureRate fails; >= succeeds)
			{ "rate-50-roll-49-fails", SampleAmountCents, new ChaosSettings { GatewayFailureRatePercent = 50, GatewayLatencyMs = 300 }, 49, true, 300, false, 0, SampleAmountCents },
			{ "rate-50-roll-50-succeeds", SampleAmountCents, new ChaosSettings { GatewayFailureRatePercent = 50, GatewayLatencyMs = 300 }, 50, false, 300, true, 1, SampleAmountCents },
			{ "rate-100-roll-99-fails", SampleAmountCents, new ChaosSettings { GatewayFailureRatePercent = 100 }, 99, true, 0, false, 0, SampleAmountCents },

			// Drop settlement (takes precedence over duplicate webhook)
			{ "drop-settlement-only", SampleAmountCents, new ChaosSettings { DropSettlementWebhook = true }, 10, false, 0, false, 0, SampleAmountCents },
			{ "drop-overrides-duplicate", SampleAmountCents, new ChaosSettings { DropSettlementWebhook = true, InjectDuplicateWebhook = true }, 10, false, 0, false, 0, SampleAmountCents },

			// Duplicate settlement webhook
			{ "duplicate-webhook", SampleAmountCents, new ChaosSettings { InjectDuplicateWebhook = true }, 10, false, 0, true, 2, SampleAmountCents },

			// Positive, negative, and minimum-1-cent clamped drift
			{ "positive-drift", SampleAmountCents, new ChaosSettings { AmountDriftCents = 500 }, 0, false, 0, true, 1, SampleAmountCents + 500 },
			{ "negative-drift", SampleAmountCents, new ChaosSettings { AmountDriftCents = -250 }, 0, false, 0, true, 1, SampleAmountCents - 250 },
			{ "extreme-negative-drift-clamped-to-1", 100, new ChaosSettings { AmountDriftCents = -500 }, 0, false, 0, true, 1, 1 },
			{ "min-amount-huge-negative-drift-clamped", 1, new ChaosSettings { AmountDriftCents = -100_000 }, 0, false, 0, true, 1, 1 },
		};

	[Theory]
	[MemberData(nameof(SimulationPlanCases))]
	public void CreatePlan_ExhaustiveChaosCombinations_ProducesExactPlan(
		string scenarioName,
		long authorizedAmountCents,
		ChaosSettings settings,
		int roll,
		bool expectedFail503,
		int expectedDelayMs,
		bool expectedEmitWebhook,
		int expectedWebhookCount,
		long expectedSettledCents)
	{
		var plan = GatewaySimulationPlanner.CreatePlan(authorizedAmountCents, settings, roll);

		plan.ShouldFailWith503.Should().Be(expectedFail503, scenarioName);
		plan.DelayMs.Should().Be(expectedDelayMs, scenarioName);
		plan.EmitSettlementWebhook.Should().Be(expectedEmitWebhook, scenarioName);
		plan.SettlementWebhookCount.Should().Be(expectedWebhookCount, scenarioName);
		plan.SettledAmountCents.Should().Be(expectedSettledCents, scenarioName);
	}

	[Theory]
	[InlineData(0L, 0, typeof(ArgumentOutOfRangeException))]
	[InlineData(-1L, 0, typeof(ArgumentOutOfRangeException))]
	[InlineData(long.MinValue, 0, typeof(ArgumentOutOfRangeException))]
	[InlineData(10_000L, -1, typeof(ArgumentOutOfRangeException))]
	[InlineData(10_000L, 100, typeof(ArgumentOutOfRangeException))]
	[InlineData(10_000L, int.MaxValue, typeof(ArgumentOutOfRangeException))]
	public void CreatePlan_InvalidAmountOrRoll_ThrowsArgumentOutOfRangeException(
		long authorizedAmountCents,
		int roll,
		Type expectedExceptionType)
	{
		var action = () => GatewaySimulationPlanner.CreatePlan(
			authorizedAmountCents,
			new ChaosSettings(),
			roll);

		action.Should().Throw<ArgumentException>()
			.Where(ex => ex.GetType() == expectedExceptionType);
	}

	[Fact]
	public void CreatePlan_NullSettings_ThrowsArgumentNullException()
	{
		var action = () => GatewaySimulationPlanner.CreatePlan(SampleAmountCents, null!, 0);

		action.Should().Throw<ArgumentNullException>();
	}
}
