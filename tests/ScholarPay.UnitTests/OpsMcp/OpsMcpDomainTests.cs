using FluentAssertions;
using Microsoft.Extensions.Configuration;
using ScholarPay.Ops.Mcp.Domain;
using Xunit;

namespace ScholarPay.UnitTests.OpsMcp;

[Trait("Category", "OpsMcp")]
public sealed class OpsMcpDomainTests
{
	[Theory]
	[InlineData("REPLAY_AFTER_OUTAGE", true)]
	[InlineData("manual-fix-01", true)]
	[InlineData("OK", true)]
	[InlineData("", false)]
	[InlineData("   ", false)]
	[InlineData("A", false)]
	[InlineData("HAS SPACE", false)]
	[InlineData("BAD/CHAR", false)]
	[InlineData("TOO_LONG_REASON_CODE_EXCEEDING_SIXTY_FOUR_CHARACTERS_LIMIT_123456", false)]
	public void ValidateReasonCode_Dataset_EnforcesCompliancePattern(string reasonCode, bool expectedValid)
	{
		var outcome = OpsMcpValidation.ValidateReasonCode(reasonCode);
		outcome.IsValid.Should().Be(expectedValid);
		if (!expectedValid)
		{
			outcome.ErrorMessage.Should().NotBeNullOrWhiteSpace();
		}
	}

	[Theory]
	[InlineData("EXC-1234ABCD", true)]
	[InlineData("PAY-99887766", true)]
	[InlineData("", false)]
	[InlineData(" ", false)]
	[InlineData("A", false)]
	[InlineData("../secret", false)]
	[InlineData("EXC 1234", false)]
	public void ValidateEntityId_Dataset_RejectsTraversalAndBlankValues(string id, bool expectedValid)
	{
		var outcome = OpsMcpValidation.ValidateEntityId(id, "ExceptionId");
		outcome.IsValid.Should().Be(expectedValid);
	}

	[Theory]
	[InlineData(null, true)]
	[InlineData("", true)]
	[InlineData("Verified in processor portal.", true)]
	public void ValidateNotes_WithinLimit_Succeeds(string? notes, bool expectedValid)
	{
		OpsMcpValidation.ValidateNotes(notes).IsValid.Should().Be(expectedValid);
	}

	[Fact]
	public void ValidateNotes_ExceedingMaxLength_Fails()
	{
		var oversized = new string('x', OpsMcpConstants.MaxNotesLength + 1);
		var outcome = OpsMcpValidation.ValidateNotes(oversized);
		outcome.IsValid.Should().BeFalse();
		outcome.ErrorMessage.Should().Contain("500");
	}

	[Theory]
	[InlineData(null, OpsMcpConstants.DefaultQueryLimit)]
	[InlineData(-5, OpsMcpConstants.MinQueryLimit)]
	[InlineData(0, OpsMcpConstants.MinQueryLimit)]
	[InlineData(10, 10)]
	[InlineData(50, 50)]
	[InlineData(999, OpsMcpConstants.MaxQueryLimit)]
	public void ClampLimit_Boundaries_ClampsToAllowedWindow(int? input, int expected)
	{
		OpsMcpValidation.ClampLimit(input).Should().Be(expected);
	}

	[Theory]
	[InlineData("7206c868f52b07eb980312e78da5ae55", true)]
	[InlineData("", false)]
	[InlineData("   ", false)]
	public void BuildTraceLinks_WithOrWithoutTraceId_ProducesValidObservabilityUrls(
		string traceId,
		bool expectTraceInUrl)
	{
		var options = new OpsMcpOptions
		{
			GrafanaBaseUrl = "http://localhost:3000",
			AspireBaseUrl = "http://localhost:18888",
		};

		var links = TraceLinkBuilder.Build(traceId, options);
		if (expectTraceInUrl)
		{
			links.TraceId.Should().Be(traceId);
			links.GrafanaTempoUrl.Should().Contain(traceId);
			links.AspireTracesUrl.Should().Be($"http://localhost:18888/traces/detail/{traceId}");
		}
		else
		{
			links.TraceId.Should().BeEmpty();
			links.GrafanaTempoUrl.Should().Be("http://localhost:3000/explore");
			links.AspireTracesUrl.Should().Be("http://localhost:18888/traces");
		}
	}

	[Theory]
	[InlineData("healthy", true, 0, 0, false, false, 0L)]
	[InlineData("HEALTHY", true, 0, 0, false, false, 0L)]
	[InlineData("gateway-503", false, 100, 0, false, false, 0L)]
	[InlineData("high-latency", false, 0, 2500, false, false, 0L)]
	[InlineData("duplicate-webhook", false, 0, 0, true, false, 0L)]
	[InlineData("dropped-settlement", false, 0, 0, false, true, 0L)]
	[InlineData("amount-drift", false, 0, 0, false, false, 500L)]
	public void ChaosPresetCatalog_KnownPresets_ResolveDeterministicSettings(
		string presetName,
		bool expectedIsReset,
		int expectedFailureRate,
		int expectedLatencyMs,
		bool expectedDuplicate,
		bool expectedDrop,
		long expectedDriftCents)
	{
		ChaosPresetCatalog.TryGetPreset(presetName, out var preset).Should().BeTrue();
		preset.Should().NotBeNull();
		preset!.IsReset.Should().Be(expectedIsReset);
		preset.Settings.GatewayFailureRatePercent.Should().Be(expectedFailureRate);
		preset.Settings.GatewayLatencyMs.Should().Be(expectedLatencyMs);
		preset.Settings.InjectDuplicateWebhook.Should().Be(expectedDuplicate);
		preset.Settings.DropSettlementWebhook.Should().Be(expectedDrop);
		preset.Settings.AmountDriftCents.Should().Be(expectedDriftCents);
	}

	[Theory]
	[InlineData(null)]
	[InlineData("")]
	[InlineData("   ")]
	[InlineData("unknown-chaos")]
	public void ChaosPresetCatalog_UnknownPresets_ReturnsFalse(string? presetName)
	{
		ChaosPresetCatalog.TryGetPreset(presetName, out var preset).Should().BeFalse();
		preset.Should().BeNull();
		ChaosPresetCatalog.AllowedNames.Should().HaveCount(6);
	}

	[Theory]
	[InlineData(null, null, null, "http://localhost:5001", "http://localhost:5002", true)]
	[InlineData("http://billing-api:8080/", "http://reconciliation-api:8080/", "false", "http://billing-api:8080", "http://reconciliation-api:8080", false)]
	[InlineData("http://billing:5001", "http://recon:5002", "true", "http://billing:5001", "http://recon:5002", true)]
	public void OpsMcpOptions_ResolveFromConfiguration_AppliesEnvironmentOverridesAndNormalizesUrls(
		string? billingEnv,
		string? reconEnv,
		string? allowMutatingEnv,
		string expectedBilling,
		string expectedRecon,
		bool expectedAllowMutating)
	{
		var data = new Dictionary<string, string?>();
		if (billingEnv is not null)
		{
			data["BILLING_API_BASE_URL"] = billingEnv;
		}

		if (reconEnv is not null)
		{
			data["RECONCILIATION_API_BASE_URL"] = reconEnv;
		}

		if (allowMutatingEnv is not null)
		{
			data["MCP_ALLOW_MUTATING_TOOLS"] = allowMutatingEnv;
		}

		var config = new ConfigurationBuilder().AddInMemoryCollection(data).Build();
		var options = OpsMcpOptions.ResolveFromConfiguration(config);

		options.BillingApiBaseUrl.Should().Be(expectedBilling);
		options.ReconciliationApiBaseUrl.Should().Be(expectedRecon);
		options.AllowMutatingTools.Should().Be(expectedAllowMutating);
	}
}

