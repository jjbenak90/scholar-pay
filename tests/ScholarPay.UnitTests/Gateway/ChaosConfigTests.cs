using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using ScholarPay.Gateway.Mock.Domain;
using ScholarPay.Gateway.Mock.Services;
using ScholarPay.Shared.Chaos;
using Xunit;

namespace ScholarPay.UnitTests.Gateway;

[Trait("Category", "Unit")]
public sealed class ChaosConfigTests
{
	public static TheoryData<ChaosSettings?, bool> ValidationCases() =>
		new()
		{
			// Happy & exact valid boundaries
			{ new ChaosSettings(), true },
			{ new ChaosSettings { GatewayFailureRatePercent = 0, GatewayLatencyMs = 0, AmountDriftCents = 0 }, true },
			{ new ChaosSettings { GatewayFailureRatePercent = 100, GatewayLatencyMs = 15_000, AmountDriftCents = 100_000, InjectDuplicateWebhook = true }, true },
			{ new ChaosSettings { GatewayFailureRatePercent = 50, GatewayLatencyMs = 750, AmountDriftCents = -100_000, DropSettlementWebhook = true }, true },

			// Non-happy: null & out-of-range bounds (including Int64 extremes)
			{ null, false },
			{ new ChaosSettings { GatewayFailureRatePercent = -1 }, false },
			{ new ChaosSettings { GatewayFailureRatePercent = 101 }, false },
			{ new ChaosSettings { GatewayLatencyMs = -1 }, false },
			{ new ChaosSettings { GatewayLatencyMs = 15_001 }, false },
			{ new ChaosSettings { AmountDriftCents = 100_001 }, false },
			{ new ChaosSettings { AmountDriftCents = -100_001 }, false },
			{ new ChaosSettings { AmountDriftCents = long.MinValue }, false },
			{ new ChaosSettings { AmountDriftCents = long.MaxValue }, false },
		};

	[Theory]
	[MemberData(nameof(ValidationCases))]
	public void Validate_ExhaustiveBoundaryCases_ReturnsExpectedResult(
		ChaosSettings? settings,
		bool expectedValid)
	{
		var result = ChaosValidator.Validate(settings);

		result.IsValid.Should().Be(expectedValid);
		if (expectedValid)
		{
			result.ErrorMessage.Should().BeNull();
		}
		else
		{
			result.ErrorMessage.Should().NotBeNullOrWhiteSpace();
		}
	}

	[Theory]
	[InlineData("  adm-001  ", "ignored-actor", "adm-001")]
	[InlineData(null, "  ops-bot  ", "ops-bot")]
	[InlineData("", "  ops-bot  ", "ops-bot")]
	[InlineData("   ", "ops-bot", "ops-bot")]
	[InlineData(null, "", "admin")]
	[InlineData("   ", "   ", "admin")]
	public void ChaosConfigStore_Update_ResolvesActorPrecedenceCorrectly(
		string? explicitUpdatedBy,
		string incomingUpdatedBy,
		string expectedActor)
	{
		var store = new ChaosConfigStore(NullLogger<ChaosConfigStore>.Instance);

		var updated = store.Update(
			new ChaosSettings { GatewayFailureRatePercent = 20, UpdatedBy = incomingUpdatedBy },
			updatedBy: explicitUpdatedBy);

		updated.UpdatedBy.Should().Be(expectedActor);
		store.GetCurrent().Should().Be(updated);
	}

	[Theory]
	[InlineData(50, 750, true, false, 125L, "adm-001", "adm-001")]
	[InlineData(100, 0, false, true, -250L, null, "system")]
	public void ChaosConfigStore_UpdateAndReset_ManagesSnapshotSafely(
		int failureRate,
		int latencyMs,
		bool duplicateWebhook,
		bool dropSettlement,
		long driftCents,
		string? resetActor,
		string expectedResetActor)
	{
		var store = new ChaosConfigStore(NullLogger<ChaosConfigStore>.Instance);

		var updated = store.Update(
			new ChaosSettings
			{
				GatewayFailureRatePercent = failureRate,
				GatewayLatencyMs = latencyMs,
				InjectDuplicateWebhook = duplicateWebhook,
				DropSettlementWebhook = dropSettlement,
				AmountDriftCents = driftCents,
			},
			updatedBy: "adm-001");

		updated.GatewayFailureRatePercent.Should().Be(failureRate);
		updated.GatewayLatencyMs.Should().Be(latencyMs);
		updated.InjectDuplicateWebhook.Should().Be(duplicateWebhook);
		updated.DropSettlementWebhook.Should().Be(dropSettlement);
		updated.AmountDriftCents.Should().Be(driftCents);
		store.GetCurrent().Should().Be(updated);

		var reset = store.Reset(resetActor);
		reset.GatewayFailureRatePercent.Should().Be(0);
		reset.GatewayLatencyMs.Should().Be(0);
		reset.InjectDuplicateWebhook.Should().BeFalse();
		reset.DropSettlementWebhook.Should().BeFalse();
		reset.AmountDriftCents.Should().Be(0);
		reset.UpdatedBy.Should().Be(expectedResetActor);
	}

	[Theory]
	[InlineData(-1, 0, 0L)]
	[InlineData(150, 0, 0L)]
	[InlineData(0, 20_000, 0L)]
	[InlineData(0, 0, long.MinValue)]
	public void ChaosConfigStore_InvalidUpdate_ThrowsAndPreservesExistingState(
		int badRate,
		int badLatency,
		long badDrift)
	{
		var store = new ChaosConfigStore(NullLogger<ChaosConfigStore>.Instance);
		var valid = store.Update(new ChaosSettings { GatewayFailureRatePercent = 25 }, "adm-001");

		var action = () => store.Update(
			new ChaosSettings
			{
				GatewayFailureRatePercent = badRate,
				GatewayLatencyMs = badLatency,
				AmountDriftCents = badDrift,
			},
			"adm-001");

		action.Should().Throw<ArgumentException>();
		store.GetCurrent().Should().Be(valid);
	}

	[Fact]
	public async Task ChaosConfigStore_ConcurrentReadsAndWrites_RemainThreadSafeAndValid()
	{
		var store = new ChaosConfigStore(NullLogger<ChaosConfigStore>.Instance);
		const int workerCount = 16;
		const int iterationsPerWorker = 50;

		var tasks = Enumerable.Range(0, workerCount).Select(workerId => Task.Run(() =>
		{
			for (var i = 0; i < iterationsPerWorker; i++)
			{
				if (workerId % 2 == 0)
				{
					store.Update(
						new ChaosSettings
						{
							GatewayFailureRatePercent = (workerId + i) % 101,
							GatewayLatencyMs = (i * 10) % 1_000,
							InjectDuplicateWebhook = i % 2 == 0,
							AmountDriftCents = (i % 5) * 100,
						},
						$"worker-{workerId}");
				}
				else
				{
					var snapshot = store.GetCurrent();
					ChaosValidator.Validate(snapshot).IsValid.Should().BeTrue();
				}
			}
		}));

		await Task.WhenAll(tasks);
		ChaosValidator.Validate(store.GetCurrent()).IsValid.Should().BeTrue();
	}
}
