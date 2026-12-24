using System.Text.Json;
using System.Text.Json.Nodes;
using FluentAssertions;
using ScholarPay.Shared.Chaos;
using ScholarPay.Shared.Contracts;
using Xunit;

namespace ScholarPay.UnitTests.Contracts;

[Trait("Category", "Contract")]
public sealed class ContractSerializationTests
{
	private const string SampleTraceId = "0123456789abcdef0123456789abcdef";
	private const long SampleAmountCents = 84_450;
	private const long SampleDriftedAmountCents = 84_200;

	private static readonly DateTimeOffset FixedTimestampUtc = new(2026, 12, 23, 18, 30, 0, TimeSpan.Zero);
	private static readonly JsonSerializerOptions WebOptions = new(JsonSerializerDefaults.Web);
	private static readonly JsonObject GoldenRoot = LoadGoldenRoot();

	public static TheoryData<string, Type, object> AllWireContracts() =>
		new()
		{
			{
				nameof(PaymentRequested),
				typeof(PaymentRequested),
				new PaymentRequested(
					PaymentId: "PAY-GOLDEN01",
					EnrollmentId: "ENR-001",
					InstallmentNumber: 1,
					InstitutionId: "INST-K12-LINCOLN",
					PayerId: "fam-001",
					AmountCents: SampleAmountCents,
					Currency: CurrencyCodes.Usd,
					PaymentMethodToken: "tok_card_demo4242",
					PaymentMethodLast4: "4242",
					IdempotencyKey: "idem-golden-01",
					TraceId: SampleTraceId,
					RequestedAtUtc: FixedTimestampUtc,
					IsReplay: false)
			},
			{
				nameof(PaymentSucceeded),
				typeof(PaymentSucceeded),
				new PaymentSucceeded(
					PaymentId: "PAY-GOLDEN01",
					EnrollmentId: "ENR-001",
					InstallmentNumber: 1,
					InstitutionId: "INST-K12-LINCOLN",
					AmountCents: SampleAmountCents,
					Currency: CurrencyCodes.Usd,
					GatewayTransactionId: "GW-GOLDEN01",
					TraceId: SampleTraceId,
					ProcessedAtUtc: FixedTimestampUtc)
			},
			{
				nameof(PaymentFailed),
				typeof(PaymentFailed),
				new PaymentFailed(
					PaymentId: "PAY-GOLDEN01",
					EnrollmentId: "ENR-001",
					InstallmentNumber: 1,
					InstitutionId: "INST-K12-LINCOLN",
					AmountCents: SampleAmountCents,
					Currency: CurrencyCodes.Usd,
					ErrorCode: "GATEWAY_503",
					ErrorMessage: "Simulated gateway outage",
					MovedToDlq: true,
					TraceId: SampleTraceId,
					FailedAtUtc: FixedTimestampUtc)
			},
			{
				nameof(PaymentReplayRequested),
				typeof(PaymentReplayRequested),
				new PaymentReplayRequested(
					PaymentId: "PAY-GOLDEN01",
					ExceptionId: "EXC-GOLDEN01",
					RequestedBy: "adm-001",
					ReasonCode: "GATEWAY_RECOVERED",
					TraceId: SampleTraceId,
					RequestedAtUtc: FixedTimestampUtc)
			},
			{
				nameof(SettlementReceived),
				typeof(SettlementReceived),
				new SettlementReceived(
					WebhookId: "WHK-GOLDEN01",
					GatewayTransactionId: "GW-GOLDEN01",
					PaymentId: "PAY-GOLDEN01",
					InstitutionId: "INST-K12-LINCOLN",
					SettledAmountCents: SampleAmountCents,
					Currency: CurrencyCodes.Usd,
					Status: PaymentStatuses.Settled,
					SettledAtUtc: FixedTimestampUtc)
			},
			{
				nameof(ReconciliationExceptionRaised),
				typeof(ReconciliationExceptionRaised),
				new ReconciliationExceptionRaised(
					ExceptionId: "EXC-GOLDEN01",
					ExceptionType: ExceptionTypes.AmountMismatch,
					PaymentId: "PAY-GOLDEN01",
					InstitutionId: "INST-K12-LINCOLN",
					TraceId: SampleTraceId,
					RaisedAtUtc: FixedTimestampUtc)
			},
			{
				nameof(GatewayChargeRequest),
				typeof(GatewayChargeRequest),
				new GatewayChargeRequest(
					PaymentId: "PAY-GOLDEN01",
					EnrollmentId: "ENR-001",
					InstallmentNumber: 1,
					InstitutionId: "INST-K12-LINCOLN",
					AmountCents: SampleAmountCents,
					Currency: CurrencyCodes.Usd,
					PaymentMethodToken: "tok_card_demo4242",
					IdempotencyKey: "idem-golden-01")
			},
			{
				nameof(GatewayChargeResponse),
				typeof(GatewayChargeResponse),
				new GatewayChargeResponse(
					GatewayTransactionId: "GW-GOLDEN01",
					PaymentId: "PAY-GOLDEN01",
					AuthorizedAmountCents: SampleAmountCents,
					Status: "Authorized",
					AuthorizedAtUtc: FixedTimestampUtc)
			},
			{
				nameof(GatewaySettlementWebhook),
				typeof(GatewaySettlementWebhook),
				new GatewaySettlementWebhook(
					WebhookId: "WHK-GOLDEN01",
					GatewayTransactionId: "GW-GOLDEN01",
					PaymentId: "PAY-GOLDEN01",
					InstitutionId: "INST-K12-LINCOLN",
					SettledAmountCents: SampleDriftedAmountCents,
					Currency: CurrencyCodes.Usd,
					Status: PaymentStatuses.Settled,
					SettledAtUtc: FixedTimestampUtc,
					ProcessorNotes: "Chaos-injected drift")
			},
			{
				nameof(ChaosSettings),
				typeof(ChaosSettings),
				new ChaosSettings
				{
					GatewayFailureRatePercent = 25,
					GatewayLatencyMs = 400,
					InjectDuplicateWebhook = true,
					DropSettlementWebhook = false,
					AmountDriftCents = -250,
					UpdatedAtUtc = FixedTimestampUtc,
					UpdatedBy = "adm-001",
				}
			},
		};

	[Theory]
	[MemberData(nameof(AllWireContracts))]
	public void WireContract_Serialization_MatchesCommittedGoldenJsonAndRoundTripsLosslessly(
		string contractName,
		Type contractType,
		object instance)
	{
		var expectedNode = GoldenRoot[contractName];
		expectedNode.Should().NotBeNull($"golden file must define contract '{contractName}'");

		var serializedJson = JsonSerializer.Serialize(instance, contractType, WebOptions);
		var actualNode = JsonNode.Parse(serializedJson);

		JsonNode.DeepEquals(actualNode, expectedNode).Should().BeTrue(
			$"wire contract '{contractName}' drifted from committed golden JSON.\nActual:   {serializedJson}\nExpected: {expectedNode!.ToJsonString()}");

		using var doc = JsonDocument.Parse(serializedJson);
		foreach (var property in doc.RootElement.EnumerateObject())
		{
			if (property.Name.EndsWith("Cents", StringComparison.Ordinal))
			{
				property.Value.ValueKind.Should().Be(JsonValueKind.Number);
				property.Value.TryGetInt64(out _).Should().BeTrue($"'{property.Name}' must serialize as integer Int64");
			}

			if (property.Name.EndsWith("Utc", StringComparison.Ordinal))
			{
				property.Value.ValueKind.Should().Be(JsonValueKind.String);
				DateTimeOffset.TryParse(property.Value.GetString(), out _).Should().BeTrue();
			}
		}

		var roundTripped = JsonSerializer.Deserialize(expectedNode!.ToJsonString(), contractType, WebOptions);
		roundTripped.Should().Be(instance);
	}

	[Theory]
	[MemberData(nameof(AllWireContracts))]
	public void WireContract_ForwardCompatibility_IgnoresUnknownFutureJsonFields(
		string contractName,
		Type contractType,
		object expectedInstance)
	{
		var cloned = GoldenRoot[contractName]!.DeepClone().AsObject();
		cloned["futureSchemaVersion"] = 2;
		cloned["futureNestedMetadata"] = new JsonObject { ["enabled"] = true, ["tag"] = "canary" };

		var deserialized = JsonSerializer.Deserialize(cloned.ToJsonString(), contractType, WebOptions);

		deserialized.Should().Be(expectedInstance);
	}

	[Theory]
	// Truncated / broken JSON syntax
	[InlineData(typeof(PaymentRequested), """{"paymentId":"PAY-1""")]
	[InlineData(typeof(GatewayChargeRequest), "not-json")]
	// Floating-point decimal sent for integer-cents field (must fail strict Int64 deserialization)
	[InlineData(typeof(GatewayChargeRequest), """{"paymentId":"PAY-1","enrollmentId":"ENR-1","installmentNumber":1,"institutionId":"INST-1","amountCents":844.50,"currency":"USD","paymentMethodToken":"tok_card_demo4242","idempotencyKey":"k1"}""")]
	[InlineData(typeof(GatewaySettlementWebhook), """{"webhookId":"WHK-1","gatewayTransactionId":"GW-1","paymentId":"PAY-1","institutionId":"INST-1","settledAmountCents":12.34,"currency":"USD","status":"Settled","settledAtUtc":"2026-12-23T18:30:00+00:00"}""")]
	// Non-numeric text sent for integer-cents field
	[InlineData(typeof(GatewayChargeRequest), """{"paymentId":"PAY-1","enrollmentId":"ENR-1","installmentNumber":1,"institutionId":"INST-1","amountCents":"eighty","currency":"USD","paymentMethodToken":"tok_card_demo4242","idempotencyKey":"k1"}""")]
	// Invalid ISO-8601 timestamp
	[InlineData(typeof(PaymentSucceeded), """{"paymentId":"PAY-1","enrollmentId":"ENR-1","installmentNumber":1,"institutionId":"INST-1","amountCents":100,"currency":"USD","gatewayTransactionId":"GW-1","traceId":"t1","processedAtUtc":"not-a-timestamp"}""")]
	public void WireContract_MalformedOrWrongTypeJson_ThrowsJsonException(
		Type contractType,
		string invalidJson)
	{
		var action = () => JsonSerializer.Deserialize(invalidJson, contractType, WebOptions);

		action.Should().Throw<JsonException>();
	}

	private static JsonObject LoadGoldenRoot()
	{
		var goldenPath = Path.Combine(
			AppContext.BaseDirectory,
			"Contracts",
			"Golden",
			"wire-contracts.golden.json");

		File.Exists(goldenPath).Should().BeTrue($"committed golden file must exist at '{goldenPath}'");
		var raw = File.ReadAllText(goldenPath);
		return JsonNode.Parse(raw)!.AsObject();
	}
}
