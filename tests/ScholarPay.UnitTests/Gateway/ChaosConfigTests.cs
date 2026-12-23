using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using ScholarPay.Gateway.Mock.Domain;
using ScholarPay.Gateway.Mock.Services;
using ScholarPay.Shared.Chaos;
using Xunit;

namespace ScholarPay.UnitTests.Gateway;

public sealed class ChaosConfigTests
{
	[Fact]
	public void Validate_ValidBoundarySettings_ReturnsSuccess()
	{
		var settings = new ChaosSettings
		{
			GatewayFailureRatePercent = ChaosBounds.MaxFailureRatePercent,
			GatewayLatencyMs = ChaosBounds.MaxLatencyMs,
			InjectDuplicateWebhook = true,
			DropSettlementWebhook = false,
			AmountDriftCents = -250,
		};

		var result = ChaosValidator.Validate(settings);

		result.IsValid.Should().BeTrue();
		result.ErrorMessage.Should().BeNull();
	}

	[Theory]
	[InlineData(-1, 0, 0)]
	[InlineData(101, 0, 0)]
	[InlineData(0, -1, 0)]
	[InlineData(0, 15_001, 0)]
	[InlineData(0, 0, 100_001)]
	[InlineData(0, 0, -100_001)]
	public void Validate_OutOfRangeSettings_ReturnsFailure(
		int failureRatePercent,
		int latencyMs,
		long amountDriftCents)
	{
		var settings = new ChaosSettings
		{
			GatewayFailureRatePercent = failureRatePercent,
			GatewayLatencyMs = latencyMs,
			AmountDriftCents = amountDriftCents,
		};

		var result = ChaosValidator.Validate(settings);

		result.IsValid.Should().BeFalse();
		result.ErrorMessage.Should().NotBeNullOrWhiteSpace();
	}

	[Fact]
	public void ChaosConfigStore_UpdateAndReset_ManagesSnapshotSafely()
	{
		var store = new ChaosConfigStore(NullLogger<ChaosConfigStore>.Instance);

		store.GetCurrent().GatewayFailureRatePercent.Should().Be(0);

		var updated = store.Update(
			new ChaosSettings
			{
				GatewayFailureRatePercent = 50,
				GatewayLatencyMs = 750,
				InjectDuplicateWebhook = true,
				AmountDriftCents = 125,
			},
			updatedBy: "adm-001");

		updated.GatewayFailureRatePercent.Should().Be(50);
		updated.GatewayLatencyMs.Should().Be(750);
		updated.InjectDuplicateWebhook.Should().BeTrue();
		updated.AmountDriftCents.Should().Be(125);
		updated.UpdatedBy.Should().Be("adm-001");
		store.GetCurrent().Should().Be(updated);

		var reset = store.Reset("adm-001");
		reset.GatewayFailureRatePercent.Should().Be(0);
		reset.GatewayLatencyMs.Should().Be(0);
		reset.InjectDuplicateWebhook.Should().BeFalse();
		reset.DropSettlementWebhook.Should().BeFalse();
		reset.AmountDriftCents.Should().Be(0);
	}

	[Fact]
	public void ChaosConfigStore_InvalidUpdate_ThrowsAndPreservesExistingState()
	{
		var store = new ChaosConfigStore(NullLogger<ChaosConfigStore>.Instance);
		var valid = store.Update(new ChaosSettings { GatewayFailureRatePercent = 25 }, "adm-001");

		var action = () => store.Update(new ChaosSettings { GatewayFailureRatePercent = 150 }, "adm-001");

		action.Should().Throw<ArgumentException>();
		store.GetCurrent().Should().Be(valid);
	}
}
