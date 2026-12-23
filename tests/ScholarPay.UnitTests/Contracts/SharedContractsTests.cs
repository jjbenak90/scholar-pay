using FluentAssertions;
using ScholarPay.Shared.Chaos;
using ScholarPay.Shared.Contracts;
using Xunit;

namespace ScholarPay.UnitTests.Contracts;

public sealed class SharedContractsTests
{
	private const long SampleAmountCents = 125_000;

	[Fact]
	public void IdPrefixes_AllDomainPrefixes_AreUniqueAndHyphenTerminated()
	{
		string[] prefixes =
		[
			IdPrefixes.Institution,
			IdPrefixes.Plan,
			IdPrefixes.Enrollment,
			IdPrefixes.Payment,
			IdPrefixes.Exception,
			IdPrefixes.GatewayTransaction,
			IdPrefixes.Webhook,
			IdPrefixes.Audit,
		];

		prefixes.Should().OnlyHaveUniqueItems();
		prefixes.Should().AllSatisfy(prefix => prefix.Should().EndWith("-"));
	}

	[Fact]
	public void ExceptionTypes_AllCodes_MatchCanonicalReconciliationKeys()
	{
		string[] exceptionTypes =
		[
			ExceptionTypes.MissingSettlement,
			ExceptionTypes.DuplicateCharge,
			ExceptionTypes.AmountMismatch,
			ExceptionTypes.OrphanSettlement,
			ExceptionTypes.DlqFailure,
		];

		exceptionTypes.Should().OnlyHaveUniqueItems();
		exceptionTypes.Should().ContainInOrder(
			"MISSING_SETTLEMENT",
			"DUPLICATE_CHARGE",
			"AMOUNT_MISMATCH",
			"ORPHAN_SETTLEMENT",
			"DLQ_FAILURE");
	}

	[Fact]
	public void PaymentRequested_DefaultCreation_SetsIsReplayFalseAndPreservesIntegerCents()
	{
		var timestamp = new DateTimeOffset(2026, 12, 23, 12, 0, 0, TimeSpan.Zero);

		var evt = MakePaymentRequested(timestamp);

		evt.IsReplay.Should().BeFalse();
		evt.AmountCents.Should().Be(SampleAmountCents);
		evt.Currency.Should().Be(CurrencyCodes.Usd);

		var replayed = evt with { IsReplay = true };
		replayed.IsReplay.Should().BeTrue();
		evt.IsReplay.Should().BeFalse();
	}

	[Fact]
	public void ChaosSettings_DefaultInstance_DisablesAllFaultInjection()
	{
		var settings = new ChaosSettings();

		settings.GatewayFailureRatePercent.Should().Be(ChaosBounds.MinFailureRatePercent);
		settings.GatewayLatencyMs.Should().Be(ChaosBounds.MinLatencyMs);
		settings.InjectDuplicateWebhook.Should().BeFalse();
		settings.DropSettlementWebhook.Should().BeFalse();
		settings.AmountDriftCents.Should().Be(0);
		settings.UpdatedBy.Should().Be("system");
	}

	private static PaymentRequested MakePaymentRequested(DateTimeOffset requestedAtUtc) =>
		new(
			PaymentId: $"{IdPrefixes.Payment}001",
			EnrollmentId: $"{IdPrefixes.Enrollment}001",
			InstallmentNumber: 1,
			InstitutionId: $"{IdPrefixes.Institution}001",
			PayerId: "payer-001",
			AmountCents: SampleAmountCents,
			Currency: CurrencyCodes.Usd,
			PaymentMethodToken: "tok_card_demo4242",
			PaymentMethodLast4: "4242",
			IdempotencyKey: "idem-001",
			TraceId: "trace-001",
			RequestedAtUtc: requestedAtUtc);
}
