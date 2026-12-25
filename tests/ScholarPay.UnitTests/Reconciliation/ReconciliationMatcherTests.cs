using FluentAssertions;
using ScholarPay.Reconciliation.Api.Domain;
using ScholarPay.Shared.Contracts;
using Xunit;

namespace ScholarPay.UnitTests.Reconciliation;

[Trait("Category", "Unit")]
[Trait("Category", "Reconciliation")]
public sealed class ReconciliationMatcherTests
{
	private static readonly DateTimeOffset BaseUtc = new(2026, 12, 25, 16, 0, 0, TimeSpan.Zero);
	private static readonly TimeSpan DefaultGrace = TimeSpan.FromSeconds(ReconciliationDefaults.MissingSettlementGracePeriodSeconds);

	[Theory]
	[InlineData(84_450L, 0)]
	[InlineData(157_125L, 2)]
	[InlineData(1L, 10)]
	[InlineData(98_765_432L, -10)] // Out-of-order: settlement arrived 10 seconds BEFORE PaymentSucceeded!
	public void Evaluate_ExactMatchingLedgerAndSettlement_ReturnsMatchedWithZeroExceptions(
		long amountCents,
		int settlementOffsetSeconds)
	{
		var ledger = MakeLedger("PAY-MATCH-1", amountCents, recordedAtUtc: BaseUtc);
		var settlement = MakeSettlement(
			"WHK-MATCH-1",
			"PAY-MATCH-1",
			amountCents,
			receivedAtUtc: BaseUtc.AddSeconds(settlementOffsetSeconds));

		var result = ReconciliationMatcher.Evaluate([ledger], [settlement], BaseUtc.AddMinutes(1), DefaultGrace);

		result.MatchedPaymentCount.Should().Be(1);
		result.PendingSettlementCount.Should().Be(0);
		result.Candidates.Should().BeEmpty();
		result.TotalExpectedCents.Should().Be(amountCents);
		result.TotalSettledCents.Should().Be(amountCents);
		result.NetDriftCents.Should().Be(0);
	}

	[Theory]
	[InlineData(0, 5, false)]
	[InlineData(4_999, 5, false)]
	[InlineData(5_000, 5, true)]
	[InlineData(60_000, 5, true)]
	[InlineData(0, 0, true)]
	public void Evaluate_MissingSettlement_RespectsGracePeriodBoundaryExactly(
		int elapsedMilliseconds,
		int graceSeconds,
		bool expectMissingSettlement)
	{
		var ledger = MakeLedger("PAY-MISS-1", 84_450, recordedAtUtc: BaseUtc);
		var evaluatedAt = BaseUtc.AddMilliseconds(elapsedMilliseconds);

		var result = ReconciliationMatcher.Evaluate(
			[ledger],
			[],
			evaluatedAt,
			TimeSpan.FromSeconds(graceSeconds));

		result.MatchedPaymentCount.Should().Be(0);
		result.TotalExpectedCents.Should().Be(84_450);
		result.TotalSettledCents.Should().Be(0);
		result.NetDriftCents.Should().Be(-84_450);

		if (expectMissingSettlement)
		{
			result.PendingSettlementCount.Should().Be(0);
			var candidate = result.Candidates.Should().ContainSingle().Subject;
			candidate.ExceptionType.Should().Be(ExceptionTypes.MissingSettlement);
			candidate.Severity.Should().Be(ReconciliationExceptionSeverities.High);
			candidate.DeduplicationKey.Should().Be("MISSING_SETTLEMENT:PAY-MISS-1");
			candidate.ExpectedAmountCents.Should().Be(84_450);
			candidate.SettledAmountCents.Should().Be(0);
			candidate.DriftAmountCents.Should().Be(-84_450);
			candidate.WebhookIds.Should().BeEmpty();
		}
		else
		{
			result.PendingSettlementCount.Should().Be(1);
			result.Candidates.Should().BeEmpty();
		}
	}

	[Theory]
	[InlineData(84_450L, 84_200L, -250L, CurrencyCodes.Usd, CurrencyCodes.Usd)]
	[InlineData(84_450L, 84_700L, 250L, CurrencyCodes.Usd, CurrencyCodes.Usd)]
	[InlineData(84_450L, 84_449L, -1L, CurrencyCodes.Usd, CurrencyCodes.Usd)]
	[InlineData(84_450L, 84_451L, 1L, CurrencyCodes.Usd, CurrencyCodes.Usd)]
	[InlineData(84_450L, 84_450L, 0L, CurrencyCodes.Usd, "EUR")]
	public void Evaluate_AmountOrCurrencyDrift_RaisesAmountMismatchWithExactIntegerDrift(
		long expectedCents,
		long settledCents,
		long expectedDriftCents,
		string ledgerCurrency,
		string settlementCurrency)
	{
		var ledger = MakeLedger("PAY-DRIFT-1", expectedCents, currency: ledgerCurrency);
		var settlement = MakeSettlement("WHK-DRIFT-1", "PAY-DRIFT-1", settledCents, currency: settlementCurrency);

		var result = ReconciliationMatcher.Evaluate([ledger], [settlement], BaseUtc.AddMinutes(1), DefaultGrace);

		result.MatchedPaymentCount.Should().Be(0);
		result.NetDriftCents.Should().Be(expectedDriftCents);

		var candidate = result.Candidates.Should().ContainSingle().Subject;
		candidate.ExceptionType.Should().Be(ExceptionTypes.AmountMismatch);
		candidate.Severity.Should().Be(ReconciliationExceptionSeverities.High);
		candidate.DeduplicationKey.Should().Be("AMOUNT_MISMATCH:PAY-DRIFT-1");
		candidate.ExpectedAmountCents.Should().Be(expectedCents);
		candidate.SettledAmountCents.Should().Be(settledCents);
		candidate.DriftAmountCents.Should().Be(expectedDriftCents);
		candidate.WebhookIds.Should().ContainSingle().Which.Should().Be("WHK-DRIFT-1");
	}

	[Theory]
	[InlineData(2, 84_450L, 84_450L, false)]
	[InlineData(3, 50_000L, 50_000L, false)]
	[InlineData(2, 84_450L, 84_200L, false)] // Duplicate where extra charge also drifted
	[InlineData(2, 84_450L, 84_450L, true)]  // Same WebhookId repeated -> deduplicated -> Matched!
	public void Evaluate_MultipleSettlementWebhooks_DistinguishesDuplicateChargeFromWebhookRedelivery(
		int webhookCount,
		long expectedCents,
		long secondAmountCents,
		bool reuseSameWebhookId)
	{
		var ledger = MakeLedger("PAY-DUP-1", expectedCents);
		var settlements = Enumerable.Range(1, webhookCount).Select(i => MakeSettlement(
			webhookId: reuseSameWebhookId ? "WHK-IDEMPOTENT-1" : $"WHK-DUP-{i}",
			paymentId: "PAY-DUP-1",
			settledAmountCents: i == 1 ? expectedCents : secondAmountCents,
			gatewayTxId: reuseSameWebhookId ? "GW-IDEMPOTENT-1" : $"GW-DUP-{i}",
			receivedAtUtc: BaseUtc.AddSeconds(i))).ToArray();

		var result = ReconciliationMatcher.Evaluate([ledger], settlements, BaseUtc.AddMinutes(1), DefaultGrace);

		if (reuseSameWebhookId)
		{
			result.MatchedPaymentCount.Should().Be(1);
			result.Candidates.Should().BeEmpty();
			result.TotalSettledCents.Should().Be(expectedCents);
			result.NetDriftCents.Should().Be(0);
		}
		else
		{
			var expectedSettled = expectedCents + (secondAmountCents * (webhookCount - 1));
			result.MatchedPaymentCount.Should().Be(0);
			result.TotalSettledCents.Should().Be(expectedSettled);
			result.NetDriftCents.Should().Be(expectedSettled - expectedCents);

			var candidate = result.Candidates.Should().ContainSingle().Subject;
			candidate.ExceptionType.Should().Be(ExceptionTypes.DuplicateCharge);
			candidate.Severity.Should().Be(ReconciliationExceptionSeverities.Critical);
			candidate.DeduplicationKey.Should().Be("DUPLICATE_CHARGE:PAY-DUP-1");
			candidate.WebhookIds.Should().HaveCount(webhookCount);
		}
	}

	[Theory]
	[InlineData(1, 0, 5, false)]
	[InlineData(1, 4_999, 5, false)]
	[InlineData(1, 5_000, 5, true)]
	[InlineData(2, 10_000, 5, true)]
	[InlineData(1, 0, 0, true)]
	public void Evaluate_OrphanSettlement_RespectsOutOfOrderGraceWindowAndAggregatesUnknownPayment(
		int orphanWebhookCount,
		int elapsedMilliseconds,
		int graceSeconds,
		bool expectOrphanException)
	{
		const long eachCents = 42_500;
		var settlements = Enumerable.Range(1, orphanWebhookCount)
			.Select(i => MakeSettlement(
				$"WHK-ORPHAN-{i}",
				"PAY-GHOST-999",
				eachCents,
				gatewayTxId: $"GW-ORPHAN-{i}",
				receivedAtUtc: BaseUtc))
			.ToArray();

		var result = ReconciliationMatcher.Evaluate(
			[],
			settlements,
			BaseUtc.AddMilliseconds(elapsedMilliseconds),
			TimeSpan.FromSeconds(graceSeconds));

		result.MatchedPaymentCount.Should().Be(0);
		result.TotalExpectedCents.Should().Be(0);
		result.TotalSettledCents.Should().Be(eachCents * orphanWebhookCount);

		if (expectOrphanException)
		{
			result.PendingSettlementCount.Should().Be(0);
			var candidate = result.Candidates.Should().ContainSingle().Subject;
			candidate.ExceptionType.Should().Be(ExceptionTypes.OrphanSettlement);
			candidate.Severity.Should().Be(ReconciliationExceptionSeverities.High);
			candidate.DeduplicationKey.Should().Be("ORPHAN_SETTLEMENT:PAY-GHOST-999");
			candidate.ExpectedAmountCents.Should().Be(0);
			candidate.SettledAmountCents.Should().Be(eachCents * orphanWebhookCount);
			candidate.DriftAmountCents.Should().Be(eachCents * orphanWebhookCount);
			candidate.WebhookIds.Should().HaveCount(orphanWebhookCount);
		}
		else
		{
			result.PendingSettlementCount.Should().Be(1);
			result.Candidates.Should().BeEmpty();
		}
	}

	[Theory]
	[InlineData(true, false, new[] { ExceptionTypes.DlqFailure })]
	[InlineData(false, false, new string[0])]
	[InlineData(true, true, new[] { ExceptionTypes.DlqFailure, ExceptionTypes.OrphanSettlement })]
	[InlineData(false, true, new[] { ExceptionTypes.OrphanSettlement })]
	public void Evaluate_FailedLedgerEntry_SurfacesDlqFailureAndDetectsUnexpectedGhostSettlement(
		bool movedToDlq,
		bool hasUnexpectedSettlement,
		string[] expectedExceptionTypes)
	{
		var failedEntry = MakeLedger(
			"PAY-DLQ-1",
			84_450,
			status: LedgerEntryStatuses.Failed,
			movedToDlq: movedToDlq,
			errorCode: "GATEWAY_503");

		var settlements = hasUnexpectedSettlement
			? new[] { MakeSettlement("WHK-GHOST-1", "PAY-DLQ-1", 84_450) }
			: Array.Empty<GatewaySettlementRecord>();

		var result = ReconciliationMatcher.Evaluate([failedEntry], settlements, BaseUtc.AddMinutes(1), DefaultGrace);

		result.MatchedPaymentCount.Should().Be(0);
		result.Candidates.Select(c => c.ExceptionType).Should().BeEquivalentTo(expectedExceptionTypes);

		if (movedToDlq)
		{
			result.Candidates.Single(c => c.ExceptionType == ExceptionTypes.DlqFailure)
				.Severity.Should().Be(ReconciliationExceptionSeverities.Critical);
		}
	}

	[Fact]
	public void Evaluate_NegativeGracePeriod_ThrowsArgumentOutOfRangeException()
	{
		var action = () => ReconciliationMatcher.Evaluate([], [], BaseUtc, TimeSpan.FromMilliseconds(-1));
		action.Should().Throw<ArgumentOutOfRangeException>();
	}

	[Theory]
	[InlineData("GATEWAY_OUTAGE_RESOLVED", true)]
	[InlineData("MANUAL-REFUND-01", true)]
	[InlineData("  VALID_TRIMMED  ", true)]
	[InlineData("AB", true)]
	[InlineData("A", false)]
	[InlineData("", false)]
	[InlineData("   ", false)]
	[InlineData(null, false)]
	[InlineData("HAS SPACE", false)]
	[InlineData("BAD$CHAR!", false)]
	[InlineData("AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA", true)]  // 64 chars
	[InlineData("AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA", false)] // 65 chars
	public void ValidateReasonCode_ExhaustiveHappyNonHappyAndBoundaryCases(string? reasonCode, bool expectedValid)
	{
		var outcome = ReconciliationMatcher.ValidateReasonCode(reasonCode);

		outcome.IsValid.Should().Be(expectedValid);
		if (!expectedValid)
		{
			outcome.ErrorMessage.Should().NotBeNullOrWhiteSpace();
		}
	}

	[Theory]
	[InlineData(null, true)]
	[InlineData("", true)]
	[InlineData("Verified bank settlement batch #44", true)]
	[InlineData(500, true)]
	[InlineData(501, false)]
	public void ValidateNotes_ExhaustiveLengthBoundaryCases(object? input, bool expectedValid)
	{
		var notes = input is int length ? new string('x', length) : input as string;
		var outcome = ReconciliationMatcher.ValidateNotes(notes);

		outcome.IsValid.Should().Be(expectedValid);
		if (!expectedValid)
		{
			outcome.ErrorMessage.Should().NotBeNullOrWhiteSpace();
		}
	}

	[Theory]
	[InlineData(ReconciliationExceptionStatuses.Open, ReconciliationExceptionStatuses.Replayed, true)]
	[InlineData(ReconciliationExceptionStatuses.Open, ReconciliationExceptionStatuses.Resolved, true)]
	[InlineData(ReconciliationExceptionStatuses.Open, ReconciliationExceptionStatuses.Dismissed, true)]
	[InlineData(ReconciliationExceptionStatuses.Open, ReconciliationExceptionStatuses.Open, false)]
	[InlineData(ReconciliationExceptionStatuses.Replayed, ReconciliationExceptionStatuses.Resolved, true)]
	[InlineData(ReconciliationExceptionStatuses.Replayed, ReconciliationExceptionStatuses.Dismissed, true)]
	[InlineData(ReconciliationExceptionStatuses.Replayed, ReconciliationExceptionStatuses.Replayed, false)]
	[InlineData(ReconciliationExceptionStatuses.Replayed, ReconciliationExceptionStatuses.Open, false)]
	[InlineData(ReconciliationExceptionStatuses.Resolved, ReconciliationExceptionStatuses.Resolved, false)]
	[InlineData(ReconciliationExceptionStatuses.Resolved, ReconciliationExceptionStatuses.Replayed, false)]
	[InlineData(ReconciliationExceptionStatuses.Resolved, ReconciliationExceptionStatuses.Dismissed, false)]
	[InlineData(ReconciliationExceptionStatuses.Dismissed, ReconciliationExceptionStatuses.Resolved, false)]
	[InlineData(ReconciliationExceptionStatuses.Dismissed, ReconciliationExceptionStatuses.Replayed, false)]
	public void CanTransitionExceptionStatus_ExhaustiveStateMachineMatrix(
		string currentStatus,
		string targetStatus,
		bool expectedAllowed)
	{
		ReconciliationMatcher.CanTransitionExceptionStatus(currentStatus, targetStatus)
			.Should().Be(expectedAllowed);
	}

	[Theory]
	[InlineData(42)]
	[InlineData(1337)]
	[InlineData(2026)]
	public void Evaluate_SeededPropertyPortfolios_AlwaysConservesTotalsAndUniqueDeduplicationKeys(int seed)
	{
		var rng = new Random(seed);

		for (var portfolio = 0; portfolio < 30; portfolio++)
		{
			var ledger = new List<LedgerEntry>();
			var settlements = new List<GatewaySettlementRecord>();
			var paymentCount = rng.Next(1, 15);

			for (var i = 0; i < paymentCount; i++)
			{
				var payId = $"PAY-P{portfolio}-{i}";
				var amount = rng.Next(100, 250_000);
				var scenario = rng.Next(0, 6);

				switch (scenario)
				{
					case 0: // Exact match
						ledger.Add(MakeLedger(payId, amount));
						settlements.Add(MakeSettlement($"WHK-{payId}", payId, amount));
						break;
					case 1: // Missing settlement
						ledger.Add(MakeLedger(payId, amount));
						break;
					case 2: // Duplicate charge
						ledger.Add(MakeLedger(payId, amount));
						settlements.Add(MakeSettlement($"WHK-{payId}-A", payId, amount));
						settlements.Add(MakeSettlement($"WHK-{payId}-B", payId, amount));
						break;
					case 3: // Amount mismatch
						ledger.Add(MakeLedger(payId, amount));
						settlements.Add(MakeSettlement($"WHK-{payId}", payId, amount + rng.Next(-99, 100)));
						break;
					case 4: // Orphan settlement
						settlements.Add(MakeSettlement($"WHK-ORPHAN-{payId}", payId, amount));
						break;
					case 5: // DLQ failure
						ledger.Add(MakeLedger(payId, amount, status: LedgerEntryStatuses.Failed, movedToDlq: true));
						break;
				}
			}

			var first = ReconciliationMatcher.Evaluate(ledger, settlements, BaseUtc.AddMinutes(5), DefaultGrace);
			var second = ReconciliationMatcher.Evaluate(
				ledger.AsEnumerable().Reverse().ToArray(),
				settlements.AsEnumerable().Reverse().ToArray(),
				BaseUtc.AddMinutes(5),
				DefaultGrace);

			first.NetDriftCents.Should().Be(first.TotalSettledCents - first.TotalExpectedCents);
			first.Candidates.Select(c => c.DeduplicationKey).Should().OnlyHaveUniqueItems();
			first.Should().BeEquivalentTo(second, "matcher must be deterministic regardless of input ordering");
		}
	}

	private static LedgerEntry MakeLedger(
		string paymentId,
		long expectedAmountCents,
		string status = LedgerEntryStatuses.Succeeded,
		bool movedToDlq = false,
		string? errorCode = null,
		string currency = CurrencyCodes.Usd,
		DateTimeOffset? recordedAtUtc = null) =>
		new(
			PaymentId: paymentId,
			EnrollmentId: "ENR-001",
			InstallmentNumber: 1,
			InstitutionId: "INST-K12-LINCOLN",
			ExpectedAmountCents: expectedAmountCents,
			Currency: currency,
			Status: status,
			GatewayTransactionId: status == LedgerEntryStatuses.Succeeded ? $"GW-{paymentId}" : null,
			ErrorCode: errorCode,
			ErrorMessage: errorCode is null ? null : "Gateway failure",
			MovedToDlq: movedToDlq,
			TraceId: $"trace-{paymentId}",
			RecordedAtUtc: recordedAtUtc ?? BaseUtc);

	private static GatewaySettlementRecord MakeSettlement(
		string webhookId,
		string paymentId,
		long settledAmountCents,
		string? gatewayTxId = null,
		string currency = CurrencyCodes.Usd,
		DateTimeOffset? receivedAtUtc = null) =>
		new(
			WebhookId: webhookId,
			GatewayTransactionId: gatewayTxId ?? $"GW-{webhookId}",
			PaymentId: paymentId,
			InstitutionId: "INST-K12-LINCOLN",
			SettledAmountCents: settledAmountCents,
			Currency: currency,
			Status: "Settled",
			SettledAtUtc: receivedAtUtc ?? BaseUtc,
			ReceivedAtUtc: receivedAtUtc ?? BaseUtc);
}
