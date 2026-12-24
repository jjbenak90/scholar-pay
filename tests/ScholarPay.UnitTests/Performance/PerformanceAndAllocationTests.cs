using System.Diagnostics;
using System.Text;
using FluentAssertions;
using ScholarPay.Billing.Api.Domain;
using ScholarPay.Shared.Security;
using Xunit;

namespace ScholarPay.UnitTests.Performance;

[Trait("Category", "Performance")]
public sealed class PerformanceAndAllocationTests
{
	private const int AdversarialInputLength = 50_000;
	private const int MaxReDoSMilliseconds = 250;
	private const int BatchIterations = 5_000;
	private const int MaxBatchMilliseconds = 2_000;
	private const string SampleWebhookSecret = "perf-webhook-secret-2026";
	private const string SampleWebhookPayload = """{"paymentId":"PAY-PERF01","settledAmountCents":84450,"currency":"USD"}""";

	public enum HotPathWorkload
	{
		SafeTokenValidation,
		EmailMasking,
		WebhookSignAndVerify,
		InstallmentScheduleGeneration,
	}

	public static TheoryData<string, string> PathologicalReDoSInputs()
	{
		var alternating = new StringBuilder(AdversarialInputLength);
		for (var i = 0; i < AdversarialInputLength / 2; i++)
		{
			alternating.Append("4-");
		}

		return new TheoryData<string, string>
		{
			{ "single-digit-50k-hyphens", "4" + new string('-', AdversarialInputLength) },
			{ "spaces-digit-hyphens", new string(' ', AdversarialInputLength / 2) + "4" + new string('-', AdversarialInputLength / 2) },
			{ "alternating-digit-hyphen", alternating.ToString() },
			{ "overlong-token-alpha", "tok_card_" + new string('a', AdversarialInputLength) },
			{ "overlong-token-digits-suffix", "tok_card_" + new string('4', AdversarialInputLength) + "!" },
			{ "twelve-digits-50k-hyphens", "123456789012" + new string('-', AdversarialInputLength) + "x" },
		};
	}

	[Theory]
	[MemberData(nameof(PathologicalReDoSInputs))]
	public void PiiRedactor_PathologicalReDoSInputs_CompletesWithinLinearTimeBudget(
		string scenarioName,
		string adversarialInput)
	{
		// Warm up compiled regex state before measuring.
		_ = PiiRedactor.IsSafePaymentToken("tok_card_warmup01");
		_ = PiiRedactor.MaskToken("tok_card_warmup01");

		var startedAt = Stopwatch.GetTimestamp();
		var isSafe = PiiRedactor.IsSafePaymentToken(adversarialInput);
		var masked = PiiRedactor.MaskToken(adversarialInput);
		var elapsedMs = Stopwatch.GetElapsedTime(startedAt).TotalMilliseconds;

		isSafe.Should().BeFalse($"adversarial scenario '{scenarioName}' must never pass token validation");
		masked.Should().NotBeNullOrEmpty();
		elapsedMs.Should().BeLessThan(
			MaxReDoSMilliseconds,
			$"regex evaluation for '{scenarioName}' must not suffer catastrophic backtracking");
	}

	[Theory]
	[InlineData(HotPathWorkload.SafeTokenValidation, 512L)]
	[InlineData(HotPathWorkload.EmailMasking, 1_024L)]
	[InlineData(HotPathWorkload.WebhookSignAndVerify, 4_096L)]
	[InlineData(HotPathWorkload.InstallmentScheduleGeneration, 4_096L)]
	public void HotPathOperations_BatchWorkload_MeetsLatencyAndAllocationBudgets(
		HotPathWorkload workload,
		long maxAllocatedBytesPerIteration)
	{
		var firstDueUtc = new DateTimeOffset(2026, 9, 1, 0, 0, 0, TimeSpan.Zero);
		var asOfUtc = new DateTimeOffset(2026, 10, 1, 0, 0, 0, TimeSpan.Zero);

		// JIT warm-up outside measurement window.
		ExecuteHotPathOnce(workload, firstDueUtc, asOfUtc);

		var bytesBefore = GC.GetAllocatedBytesForCurrentThread();
		var startedAt = Stopwatch.GetTimestamp();

		for (var i = 0; i < BatchIterations; i++)
		{
			ExecuteHotPathOnce(workload, firstDueUtc, asOfUtc);
		}

		var elapsedMs = Stopwatch.GetElapsedTime(startedAt).TotalMilliseconds;
		var allocatedBytes = GC.GetAllocatedBytesForCurrentThread() - bytesBefore;
		var bytesPerIteration = allocatedBytes / BatchIterations;

		elapsedMs.Should().BeLessThan(
			MaxBatchMilliseconds,
			$"{workload} x {BatchIterations} should complete well within latency budget");
		bytesPerIteration.Should().BeLessThanOrEqualTo(
			maxAllocatedBytesPerIteration,
			$"{workload} should stay within per-operation heap allocation budget");
	}

	private static void ExecuteHotPathOnce(
		HotPathWorkload workload,
		DateTimeOffset firstDueUtc,
		DateTimeOffset asOfUtc)
	{
		switch (workload)
		{
			case HotPathWorkload.SafeTokenValidation:
				_ = PiiRedactor.IsSafePaymentToken("tok_card_demo4242");
				_ = PiiRedactor.IsSafePaymentToken("4111-1111-1111-1111");
				break;

			case HotPathWorkload.EmailMasking:
				_ = PiiRedactor.MaskEmail("jordan.rivera@example.com");
				break;

			case HotPathWorkload.WebhookSignAndVerify:
				var sig = WebhookSigner.ComputeSignature(SampleWebhookPayload, SampleWebhookSecret);
				_ = WebhookSigner.VerifySignature(SampleWebhookPayload, sig, SampleWebhookSecret);
				break;

			case HotPathWorkload.InstallmentScheduleGeneration:
				_ = InstallmentScheduleCalculator.GenerateSchedule(844_500, 10, firstDueUtc, asOfUtc);
				break;

			default:
				throw new ArgumentOutOfRangeException(nameof(workload), workload, "Unknown workload.");
		}
	}
}
