using System.Globalization;
using System.Text;
using FluentAssertions;
using ScholarPay.Billing.Api.Domain;
using ScholarPay.Gateway.Mock.Domain;
using ScholarPay.Shared.Chaos;
using ScholarPay.Shared.Contracts;
using ScholarPay.Shared.Security;
using Xunit;

namespace ScholarPay.UnitTests.Domain;

[Trait("Category", "Property")]
public sealed class DomainInvariantPropertyTests
{
	private const int CasesPerSeed = 40;
	private const int PansPerCombination = 10;
	private const int Sha256HexLength = 64;
	private const int SignatureLength = 71;

	public enum PanSeparatorStyle
	{
		None,
		Hyphen,
		Space,
		Mixed,
	}

	[Theory]
	[InlineData(101, 24L, 500L)]
	[InlineData(202, 501L, 100_000L)]
	[InlineData(303, 100_001L, 1_000_000L)]
	[InlineData(404, 1_000_001L, 25_000_000L)]
	[InlineData(505, 25_000_001L, 100_000_000L)]
	public void InstallmentSchedule_GeneratedTuples_AlwaysConservesEveryCentWithStrictOrdering(
		int seed,
		long minTotalCents,
		long maxTotalCents)
	{
		var random = new Random(seed);
		var asOfUtc = new DateTimeOffset(2026, 10, 15, 12, 0, 0, TimeSpan.Zero);

		for (var iteration = 0; iteration < CasesPerSeed; iteration++)
		{
			var totalCents = random.NextInt64(minTotalCents, maxTotalCents + 1);
			var installmentCount = random.Next(
				InstallmentScheduleCalculator.MinInstallmentCount,
				InstallmentScheduleCalculator.MaxInstallmentCount + 1);
			var monthOffset = random.Next(-6, 6);
			var dayOfMonth = random.Next(1, 29);
			var firstDueUtc = new DateTimeOffset(2026, 10, dayOfMonth, 0, 0, 0, TimeSpan.Zero)
				.AddMonths(monthOffset);

			var schedule = InstallmentScheduleCalculator.GenerateSchedule(
				totalCents,
				installmentCount,
				firstDueUtc,
				asOfUtc);

			schedule.Should().HaveCount(installmentCount);
			schedule.Sum(item => item.AmountCents).Should().Be(totalCents);
			schedule.Should().AllSatisfy(item => item.AmountCents.Should().BeGreaterThan(0));
			(schedule.Max(item => item.AmountCents) - schedule.Min(item => item.AmountCents))
				.Should().BeLessThanOrEqualTo(1);

			for (var index = 0; index < schedule.Count; index++)
			{
				var item = schedule[index];
				item.InstallmentNumber.Should().Be(index + 1);

				var expectedStatus = item.DueDateUtc <= asOfUtc
					? InstallmentStatuses.Due
					: InstallmentStatuses.Upcoming;
				item.Status.Should().Be(expectedStatus);

				if (index > 0)
				{
					item.DueDateUtc.Should().BeAfter(schedule[index - 1].DueDateUtc);
				}
			}
		}
	}

	[Theory]
	[InlineData(11)]
	[InlineData(22)]
	[InlineData(33)]
	[InlineData(44)]
	[InlineData(55)]
	public void IdempotencyHasher_GeneratedTuples_IsDeterministicNormalizedAndCollisionFree(int seed)
	{
		var random = new Random(seed);
		var seenHashes = new HashSet<string>(StringComparer.Ordinal);
		string[] currencies = [CurrencyCodes.Usd, "CAD", "EUR", "GBP"];

		for (var iteration = 0; iteration < CasesPerSeed; iteration++)
		{
			var enrollmentId = $"ENR-{seed:D2}-{iteration:D3}";
			var installmentNumber = random.Next(1, 25);
			var amountCents = random.NextInt64(100, 10_000_000);
			var currency = currencies[random.Next(currencies.Length)];
			var token = $"tok_card_{seed:D2}abc{iteration:D4}";

			var canonicalHash = IdempotencyRequestHasher.ComputePaymentHash(
				enrollmentId,
				installmentNumber,
				amountCents,
				currency,
				token);

			var paddedLowerCurrencyHash = IdempotencyRequestHasher.ComputePaymentHash(
				$"  {enrollmentId}  ",
				installmentNumber,
				amountCents,
				$" {currency.ToLowerInvariant()} ",
				$" {token} ");

			canonicalHash.Should().HaveLength(Sha256HexLength);
			canonicalHash.Should().Be(canonicalHash.ToLowerInvariant());
			canonicalHash.Should().Be(paddedLowerCurrencyHash);

			// Single-field mutations must always produce distinct hashes.
			IdempotencyRequestHasher.ComputePaymentHash(
				enrollmentId + "X",
				installmentNumber,
				amountCents,
				currency,
				token).Should().NotBe(canonicalHash);

			IdempotencyRequestHasher.ComputePaymentHash(
				enrollmentId,
				installmentNumber + 1,
				amountCents,
				currency,
				token).Should().NotBe(canonicalHash);

			IdempotencyRequestHasher.ComputePaymentHash(
				enrollmentId,
				installmentNumber,
				amountCents + 1,
				currency,
				token).Should().NotBe(canonicalHash);

			IdempotencyRequestHasher.ComputePaymentHash(
				enrollmentId,
				installmentNumber,
				amountCents,
				currency == CurrencyCodes.Usd ? "CAD" : CurrencyCodes.Usd,
				token).Should().NotBe(canonicalHash);

			IdempotencyRequestHasher.ComputePaymentHash(
				enrollmentId,
				installmentNumber,
				amountCents,
				currency,
				token + "9").Should().NotBe(canonicalHash);

			// Embedded pipe delimiter must never collide with adjacent numeric fields.
			IdempotencyRequestHasher.ComputePaymentHash(
				$"{enrollmentId}|{installmentNumber}",
				1,
				amountCents,
				currency,
				token).Should().NotBe(canonicalHash);

			seenHashes.Add(canonicalHash).Should().BeTrue("distinct tuples must not collide");
		}
	}

	public static TheoryData<int, PanSeparatorStyle> GeneratedPanPropertyCases()
	{
		var data = new TheoryData<int, PanSeparatorStyle>();
		int[] panLengths = [13, 14, 15, 16, 17, 18, 19];
		PanSeparatorStyle[] styles =
		[
			PanSeparatorStyle.None,
			PanSeparatorStyle.Hyphen,
			PanSeparatorStyle.Space,
			PanSeparatorStyle.Mixed,
		];

		foreach (var length in panLengths)
		{
			foreach (var style in styles)
			{
				data.Add(length, style);
			}
		}

		return data;
	}

	[Theory]
	[MemberData(nameof(GeneratedPanPropertyCases))]
	public void PiiRedactor_GeneratedRawPans_AlwaysRejectedAndFullyRedacted(
		int digitCount,
		PanSeparatorStyle separatorStyle)
	{
		var random = new Random((digitCount * 100) + (int)separatorStyle);

		for (var iteration = 0; iteration < PansPerCombination; iteration++)
		{
			var rawDigits = GenerateDigitString(random, digitCount);
			var formattedPan = FormatPan(rawDigits, separatorStyle, random);

			PiiRedactor.IsSafePaymentToken(formattedPan).Should().BeFalse();
			PiiRedactor.IsSafePaymentToken($"tok_card_{rawDigits}").Should().BeFalse();
			PiiRedactor.MaskToken(formattedPan).Should().Be("[redacted]");
		}
	}

	[Theory]
	[InlineData(701)]
	[InlineData(702)]
	[InlineData(703)]
	[InlineData(704)]
	[InlineData(705)]
	public void PiiRedactor_GeneratedEmails_NeverLeakFullLocalPart(int seed)
	{
		var random = new Random(seed);
		const string localAlphabet = "abcdefghijklmnopqrstuvwxyz0123456789._+-";
		string[] domains = ["example.com", "lincoln.edu", "sub.heartland.edu", "school.org"];

		for (var iteration = 0; iteration < CasesPerSeed; iteration++)
		{
			var localLength = random.Next(2, 18);
			var localBuilder = new StringBuilder(localLength);
			localBuilder.Append((char)('a' + random.Next(26)));
			for (var i = 1; i < localLength; i++)
			{
				localBuilder.Append(localAlphabet[random.Next(localAlphabet.Length)]);
			}

			var local = localBuilder.ToString();
			var domain = domains[random.Next(domains.Length)];
			var email = $"{local}@{domain}";

			var masked = PiiRedactor.MaskEmail(email);

			masked.Should().NotBe(email);
			masked.Should().Be($"{local[0]}***@{domain}");
			masked.Should().NotContain(local);
		}
	}

	[Theory]
	[InlineData(801)]
	[InlineData(802)]
	[InlineData(803)]
	[InlineData(804)]
	[InlineData(805)]
	public void WebhookSigner_GeneratedUtf8Payloads_RoundTripsAndRejectsAnySingleCharMutation(int seed)
	{
		var random = new Random(seed);
		const string alphabet = "abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789{}:,\"[]-_ éñü€";

		for (var iteration = 0; iteration < CasesPerSeed; iteration++)
		{
			var payloadLength = random.Next(1, 160);
			var secretLength = random.Next(8, 48);
			var payload = GenerateString(random, alphabet, payloadLength);
			var secret = GenerateString(random, alphabet, secretLength).Trim();
			if (string.IsNullOrWhiteSpace(secret))
			{
				secret = "fallback-secret";
			}

			var signature = WebhookSigner.ComputeSignature(payload, secret);

			signature.Should().HaveLength(SignatureLength);
			WebhookSigner.VerifySignature(payload, signature, secret).Should().BeTrue();

			// Mutate a character at a random index inside the payload.
			var mutateIndex = random.Next(payload.Length);
			var replacementChar = payload[mutateIndex] == 'A' ? 'B' : 'A';
			var mutatedPayload = string.Create(
				payload.Length,
				(payload, mutateIndex, replacementChar),
				static (span, state) =>
				{
					state.payload.AsSpan().CopyTo(span);
					span[state.mutateIndex] = state.replacementChar;
				});

			WebhookSigner.VerifySignature(mutatedPayload, signature, secret).Should().BeFalse();

			// Mutate a hex character inside the signature itself.
			var sigMutateIndex = random.Next("sha256=".Length, signature.Length);
			var replacementHex = signature[sigMutateIndex] == '0' ? '1' : '0';
			var mutatedSignature = string.Create(
				signature.Length,
				(signature, sigMutateIndex, replacementHex),
				static (span, state) =>
				{
					state.signature.AsSpan().CopyTo(span);
					span[state.sigMutateIndex] = state.replacementHex;
				});

			WebhookSigner.VerifySignature(payload, mutatedSignature, secret).Should().BeFalse();
		}
	}

	[Theory]
	[InlineData(901)]
	[InlineData(902)]
	[InlineData(903)]
	[InlineData(904)]
	[InlineData(905)]
	public void GatewaySimulationPlanner_GeneratedChaosTuples_PreservesAllSafetyInvariants(int seed)
	{
		var random = new Random(seed);

		for (var iteration = 0; iteration < CasesPerSeed; iteration++)
		{
			var authorizedCents = random.NextInt64(1, 5_000_000);
			var settings = new ChaosSettings
			{
				GatewayFailureRatePercent = random.Next(
					ChaosBounds.MinFailureRatePercent,
					ChaosBounds.MaxFailureRatePercent + 1),
				GatewayLatencyMs = random.Next(ChaosBounds.MinLatencyMs, ChaosBounds.MaxLatencyMs + 1),
				InjectDuplicateWebhook = random.Next(2) == 1,
				DropSettlementWebhook = random.Next(2) == 1,
				AmountDriftCents = random.NextInt64(
					-ChaosValidator.MaxAbsAmountDriftCents,
					ChaosValidator.MaxAbsAmountDriftCents + 1),
			};
			var roll = random.Next(
				GatewaySimulationPlanner.MinRollInclusive,
				GatewaySimulationPlanner.MaxRollExclusive);

			var plan = GatewaySimulationPlanner.CreatePlan(authorizedCents, settings, roll);

			plan.DelayMs.Should().Be(settings.GatewayLatencyMs);
			plan.SettledAmountCents.Should().BeGreaterThanOrEqualTo(1);

			var expected503 = roll < settings.GatewayFailureRatePercent;
			plan.ShouldFailWith503.Should().Be(expected503);

			if (expected503 || settings.DropSettlementWebhook)
			{
				plan.EmitSettlementWebhook.Should().BeFalse();
				plan.SettlementWebhookCount.Should().Be(0);
			}
			else
			{
				plan.EmitSettlementWebhook.Should().BeTrue();
				plan.SettlementWebhookCount.Should().Be(settings.InjectDuplicateWebhook ? 2 : 1);
				var expectedSettled = Math.Max(1L, authorizedCents + settings.AmountDriftCents);
				plan.SettledAmountCents.Should().Be(expectedSettled);
			}
		}
	}

	private static string GenerateDigitString(Random random, int length)
	{
		var builder = new StringBuilder(length);
		for (var i = 0; i < length; i++)
		{
			builder.Append(random.Next(0, 10).ToString(CultureInfo.InvariantCulture));
		}

		return builder.ToString();
	}

	private static string FormatPan(string rawDigits, PanSeparatorStyle style, Random random)
	{
		if (style == PanSeparatorStyle.None)
		{
			return rawDigits;
		}

		var builder = new StringBuilder(rawDigits.Length + 6);
		for (var i = 0; i < rawDigits.Length; i++)
		{
			if (i > 0 && i % 4 == 0)
			{
				var separator = style switch
				{
					PanSeparatorStyle.Hyphen => '-',
					PanSeparatorStyle.Space => ' ',
					_ => random.Next(2) == 0 ? '-' : ' ',
				};
				builder.Append(separator);
			}

			builder.Append(rawDigits[i]);
		}

		return builder.ToString();
	}

	private static string GenerateString(Random random, string alphabet, int length)
	{
		var builder = new StringBuilder(length);
		for (var i = 0; i < length; i++)
		{
			builder.Append(alphabet[random.Next(alphabet.Length)]);
		}

		return builder.ToString();
	}
}
