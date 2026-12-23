using FluentAssertions;
using ScholarPay.Gateway.Mock.Domain;
using ScholarPay.Shared.Chaos;
using Xunit;

namespace ScholarPay.UnitTests.Gateway;

public sealed class GatewaySimulationPlannerTests
{
	private const long SampleAmountCents = 84_450;

	[Fact]
	public void CreatePlan_DefaultChaosSettings_EmitsSingleExactSettlementWebhook()
	{
		var plan = GatewaySimulationPlanner.CreatePlan(
			SampleAmountCents,
			new ChaosSettings(),
			randomRoll0To99: 0);

		plan.ShouldFailWith503.Should().BeFalse();
		plan.DelayMs.Should().Be(0);
		plan.EmitSettlementWebhook.Should().BeTrue();
		plan.SettlementWebhookCount.Should().Be(1);
		plan.SettledAmountCents.Should().Be(SampleAmountCents);
	}

	[Fact]
	public void CreatePlan_FailureRateBoundary_FailsBelowThresholdAndSucceedsAtOrAbove()
	{
		var settings = new ChaosSettings { GatewayFailureRatePercent = 50, GatewayLatencyMs = 300 };

		var failingPlan = GatewaySimulationPlanner.CreatePlan(SampleAmountCents, settings, randomRoll0To99: 49);
		var succeedingPlan = GatewaySimulationPlanner.CreatePlan(SampleAmountCents, settings, randomRoll0To99: 50);

		failingPlan.ShouldFailWith503.Should().BeTrue();
		failingPlan.EmitSettlementWebhook.Should().BeFalse();
		failingPlan.SettlementWebhookCount.Should().Be(0);
		failingPlan.DelayMs.Should().Be(300);

		succeedingPlan.ShouldFailWith503.Should().BeFalse();
		succeedingPlan.EmitSettlementWebhook.Should().BeTrue();
		succeedingPlan.SettlementWebhookCount.Should().Be(1);
	}

	[Fact]
	public void CreatePlan_DropSettlementEnabled_AuthorizesWithoutEmittingWebhook()
	{
		var settings = new ChaosSettings { DropSettlementWebhook = true };

		var plan = GatewaySimulationPlanner.CreatePlan(SampleAmountCents, settings, randomRoll0To99: 10);

		plan.ShouldFailWith503.Should().BeFalse();
		plan.EmitSettlementWebhook.Should().BeFalse();
		plan.SettlementWebhookCount.Should().Be(0);
	}

	[Fact]
	public void CreatePlan_DuplicateWebhookEnabled_SchedulesTwoSettlementWebhooks()
	{
		var settings = new ChaosSettings { InjectDuplicateWebhook = true };

		var plan = GatewaySimulationPlanner.CreatePlan(SampleAmountCents, settings, randomRoll0To99: 10);

		plan.ShouldFailWith503.Should().BeFalse();
		plan.EmitSettlementWebhook.Should().BeTrue();
		plan.SettlementWebhookCount.Should().Be(2);
	}

	[Fact]
	public void CreatePlan_AmountDriftConfigured_AppliesDriftAndClampsToMinimumOneCent()
	{
		var minusDrift = GatewaySimulationPlanner.CreatePlan(
			SampleAmountCents,
			new ChaosSettings { AmountDriftCents = -250 },
			randomRoll0To99: 0);

		var extremeNegativeDrift = GatewaySimulationPlanner.CreatePlan(
			100,
			new ChaosSettings { AmountDriftCents = -500 },
			randomRoll0To99: 0);

		minusDrift.SettledAmountCents.Should().Be(SampleAmountCents - 250);
		extremeNegativeDrift.SettledAmountCents.Should().Be(1);
	}
}
