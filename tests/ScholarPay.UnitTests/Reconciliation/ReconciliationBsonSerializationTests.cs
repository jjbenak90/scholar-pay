using FluentAssertions;
using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using ScholarPay.Reconciliation.Api.Domain;
using ScholarPay.Reconciliation.Api.Infrastructure;
using ScholarPay.Shared.Contracts;
using Xunit;

namespace ScholarPay.UnitTests.Reconciliation;

[Trait("Category", "Contract")]
[Trait("Category", "Reconciliation")]
public sealed class ReconciliationBsonSerializationTests
{
	private static readonly DateTimeOffset FixedUtc = new(2026, 12, 25, 16, 30, 0, TimeSpan.Zero);

	static ReconciliationBsonSerializationTests()
	{
		ReconciliationMongoContext.EnsureBsonConfigured();
	}

	public static TheoryData<string, Type, object> ReconciliationMongoDocuments() =>
		new()
		{
			{
				"LedgerEntry_Succeeded",
				typeof(LedgerEntry),
				new LedgerEntry(
					PaymentId: "PAY-REC-001",
					EnrollmentId: "ENR-001",
					InstallmentNumber: 1,
					InstitutionId: "INST-K12-LINCOLN",
					ExpectedAmountCents: 84_450,
					Currency: CurrencyCodes.Usd,
					Status: LedgerEntryStatuses.Succeeded,
					GatewayTransactionId: "GW-REC-001",
					ErrorCode: null,
					ErrorMessage: null,
					MovedToDlq: false,
					TraceId: "trace-rec-001",
					RecordedAtUtc: FixedUtc)
			},
			{
				"LedgerEntry_FailedDlq",
				typeof(LedgerEntry),
				new LedgerEntry(
					PaymentId: "PAY-REC-002",
					EnrollmentId: "ENR-002",
					InstallmentNumber: 1,
					InstitutionId: "INST-HED-HEARTLAND",
					ExpectedAmountCents: 157_125,
					Currency: CurrencyCodes.Usd,
					Status: LedgerEntryStatuses.Failed,
					GatewayTransactionId: null,
					ErrorCode: "GATEWAY_503",
					ErrorMessage: "Simulated outage",
					MovedToDlq: true,
					TraceId: "trace-rec-002",
					RecordedAtUtc: FixedUtc)
			},
			{
				"GatewaySettlementRecord_Drifted",
				typeof(GatewaySettlementRecord),
				new GatewaySettlementRecord(
					WebhookId: "WHK-REC-001",
					GatewayTransactionId: "GW-REC-001",
					PaymentId: "PAY-REC-001",
					InstitutionId: "INST-K12-LINCOLN",
					SettledAmountCents: 84_200,
					Currency: CurrencyCodes.Usd,
					Status: "Settled",
					SettledAtUtc: FixedUtc,
					ReceivedAtUtc: FixedUtc.AddSeconds(1),
					ProcessorNotes: "Chaos drift -250 cents",
					RawPayloadJson: """{"webhookId":"WHK-REC-001"}""")
			},
			{
				"ReconciliationExceptionRecord_OpenAmountMismatch",
				typeof(ReconciliationExceptionRecord),
				new ReconciliationExceptionRecord(
					Id: "EXC-REC-001",
					DeduplicationKey: "AMOUNT_MISMATCH:PAY-REC-001",
					ExceptionType: ExceptionTypes.AmountMismatch,
					Severity: ReconciliationExceptionSeverities.High,
					Status: ReconciliationExceptionStatuses.Open,
					PaymentId: "PAY-REC-001",
					InstitutionId: "INST-K12-LINCOLN",
					ExpectedAmountCents: 84_450,
					SettledAmountCents: 84_200,
					DriftAmountCents: -250,
					Currency: CurrencyCodes.Usd,
					GatewayTransactionId: "GW-REC-001",
					WebhookIds: ["WHK-REC-001"],
					Summary: "Drift of -250 cents",
					InternalSnapshotJson: """{"expectedAmountCents":84450}""",
					GatewaySnapshotJson: """{"settledAmountCents":84200}""",
					TraceId: "trace-rec-001",
					RaisedAtUtc: FixedUtc)
			},
			{
				"AuditEntry_ImmutableResolution",
				typeof(AuditEntry),
				new AuditEntry(
					Id: "AUD-REC-001",
					Actor: "adm-001",
					Action: AuditActions.ExceptionResolved,
					TargetId: "EXC-REC-001",
					PaymentId: "PAY-REC-001",
					ReasonCode: "BANK_ADJUSTMENT_POSTED",
					Notes: "Verified credit memo #104",
					TraceId: "trace-rec-001",
					OccurredAtUtc: FixedUtc.AddMinutes(5))
			},
		};

	[Theory]
	[MemberData(nameof(ReconciliationMongoDocuments))]
	public void ReconciliationDocument_BsonRoundTrip_PreservesInt64CentsIsoDatesAndNaturalIds(
		string scenarioName,
		Type documentType,
		object originalDocument)
	{
		var bsonDocument = originalDocument.ToBsonDocument(documentType);

		foreach (var element in bsonDocument.Elements)
		{
			if (element.Name.EndsWith("Cents", StringComparison.Ordinal) && !element.Value.IsBsonNull)
			{
				element.Value.BsonType.Should().Be(
					BsonType.Int64,
					$"'{scenarioName}.{element.Name}' must serialize as BSON Int64");
			}

			if (element.Name.EndsWith("Utc", StringComparison.Ordinal) && !element.Value.IsBsonNull)
			{
				element.Value.BsonType.Should().Be(
					BsonType.String,
					$"'{scenarioName}.{element.Name}' must serialize as ISO-8601 BSON String");
			}
		}

		var rawBytes = bsonDocument.ToBson();
		var deserialized = BsonSerializer.Deserialize(rawBytes, documentType);

		deserialized.Should().BeEquivalentTo(originalDocument, $"BSON round-trip for '{scenarioName}' must be lossless");
	}
}
