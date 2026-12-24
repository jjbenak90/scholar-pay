using FluentAssertions;
using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using MongoDB.Driver;
using ScholarPay.Billing.Api.Domain;
using ScholarPay.Billing.Api.Infrastructure;
using ScholarPay.Shared.Contracts;
using Xunit;

namespace ScholarPay.UnitTests.Billing;

[Trait("Category", "Contract")]
public sealed class BillingBsonSerializationTests
{
	private const long LargeTuitionCents = 98_765_432_100;
	private static readonly DateTimeOffset FixedUtc = new(2026, 12, 23, 18, 30, 0, TimeSpan.Zero);

	static BillingBsonSerializationTests()
	{
		// Triggers BillingMongoContext's static DateTimeOffset ISO-8601 BsonType.String serializer
		// without opening any network connection to MongoDB.
		_ = new BillingMongoContext(
			new MongoClient("mongodb://127.0.0.1:27017"),
			new MongoOptions { DatabaseName = "bson_contract_unit_test" });
	}

	public static TheoryData<string, Type, object> BillingMongoDocuments() =>
		new()
		{
			{
				"Institution_K12",
				typeof(Institution),
				new Institution(
					Id: "INST-K12-LINCOLN",
					Name: "Lincoln Prep Academy",
					InstitutionType: InstitutionTypes.K12,
					TermLabel: "2026-2027 Academic Year")
			},
			{
				"PaymentPlanTemplate_LargeCents",
				typeof(PaymentPlanTemplate),
				new PaymentPlanTemplate(
					Id: "PLAN-K12-ANNUAL",
					InstitutionId: "INST-K12-LINCOLN",
					Name: "10-Month K-12 Plan",
					Description: "Annual tuition split",
					TotalTuitionCents: LargeTuitionCents,
					EnrollmentFeeCents: 4_500,
					InstallmentCount: 10,
					Currency: CurrencyCodes.Usd,
					AllowAutopay: true,
					CreatedAtUtc: FixedUtc)
			},
			{
				"TokenizedPaymentMethod_DefaultCard",
				typeof(TokenizedPaymentMethod),
				new TokenizedPaymentMethod(
					Id: "PM-001",
					PayerId: "fam-001",
					MethodType: PaymentMethodTypes.Card,
					Brand: "Visa",
					Token: "tok_card_demo4242",
					Last4: "4242",
					IsDefault: true,
					AddedAtUtc: FixedUtc)
			},
			{
				"StudentEnrollment_MixedInstallmentStates",
				typeof(StudentEnrollment),
				new StudentEnrollment(
					Id: "ENR-001",
					InstitutionId: "INST-K12-LINCOLN",
					PlanTemplateId: "PLAN-K12-ANNUAL",
					StudentName: "Maya Rivera",
					PayerId: "fam-001",
					PayerName: "Jordan Rivera",
					PayerEmail: "jordan.rivera@example.com",
					TotalAmountCents: 168_900,
					Currency: CurrencyCodes.Usd,
					AutopayEnabled: true,
					DefaultPaymentMethodToken: "tok_card_demo4242",
					Installments:
					[
						new Installment(1, FixedUtc.AddMonths(-1), 84_450, InstallmentStatuses.Paid, "PAY-001", FixedUtc),
						new Installment(2, FixedUtc.AddMonths(1), 84_450, InstallmentStatuses.Upcoming, null, null),
					],
					EnrolledAtUtc: FixedUtc)
			},
			{
				"PaymentRecord_PendingWithNullOptionals",
				typeof(PaymentRecord),
				new PaymentRecord(
					Id: "PAY-001",
					EnrollmentId: "ENR-001",
					InstallmentNumber: 1,
					InstitutionId: "INST-K12-LINCOLN",
					PayerId: "fam-001",
					AmountCents: 84_450,
					Currency: CurrencyCodes.Usd,
					PaymentMethodToken: "tok_card_demo4242",
					PaymentMethodLast4: "4242",
					IdempotencyKey: "idem-001",
					Status: PaymentStatuses.Pending,
					TraceId: "trace-001",
					CreatedAtUtc: FixedUtc,
					UpdatedAtUtc: FixedUtc)
			},
			{
				"PaymentRecord_FailedWithGatewayAndErrorFields",
				typeof(PaymentRecord),
				new PaymentRecord(
					Id: "PAY-002",
					EnrollmentId: "ENR-001",
					InstallmentNumber: 2,
					InstitutionId: "INST-K12-LINCOLN",
					PayerId: "fam-001",
					AmountCents: 84_450,
					Currency: CurrencyCodes.Usd,
					PaymentMethodToken: "tok_ach_demo9911",
					PaymentMethodLast4: "9911",
					IdempotencyKey: "idem-002",
					Status: PaymentStatuses.Failed,
					TraceId: "trace-002",
					CreatedAtUtc: FixedUtc,
					UpdatedAtUtc: FixedUtc.AddSeconds(30),
					GatewayTransactionId: "GW-002",
					ErrorCode: "GATEWAY_503",
					ErrorMessage: "Simulated outage")
			},
			{
				"IdempotencyRecord_CachedAccepted",
				typeof(IdempotencyRecord),
				new IdempotencyRecord(
					Id: "IDEM-001",
					PayerId: "fam-001",
					IdempotencyKey: "idem-001",
					RequestHash: new string('a', 64),
					PaymentId: "PAY-001",
					ResponsePayloadJson: """{"id":"PAY-001"}""",
					StatusCode: 202,
					CreatedAtUtc: FixedUtc)
			},
			{
				"OutboxMessage_Unpublished",
				typeof(OutboxMessage),
				new OutboxMessage(
					Id: "OUT-001",
					EventType: OutboxMessage.PaymentRequestedEventType,
					PayloadJson: """{"paymentId":"PAY-001"}""",
					TraceId: "trace-001",
					CreatedAtUtc: FixedUtc,
					PublishedAtUtc: null,
					PublishAttempts: 0)
			},
			{
				"OutboxMessage_PublishedAfterRetry",
				typeof(OutboxMessage),
				new OutboxMessage(
					Id: "OUT-002",
					EventType: OutboxMessage.PaymentRequestedEventType,
					PayloadJson: """{"paymentId":"PAY-002"}""",
					TraceId: "trace-002",
					CreatedAtUtc: FixedUtc,
					PublishedAtUtc: FixedUtc.AddSeconds(5),
					PublishAttempts: 2)
			},
			{
				"OutboxMessage_DeadLetteredPoisonPill",
				typeof(OutboxMessage),
				new OutboxMessage(
					Id: "OUT-003",
					EventType: OutboxMessage.PaymentRequestedEventType,
					PayloadJson: "{corrupted",
					TraceId: "trace-003",
					CreatedAtUtc: FixedUtc,
					PublishedAtUtc: null,
					PublishAttempts: OutboxMessage.MaxPublishAttempts,
					DeadLetteredAtUtc: FixedUtc.AddMinutes(1),
					LastError: "Malformed JSON payload")
			},
		};

	[Theory]
	[MemberData(nameof(BillingMongoDocuments))]
	public void BillingDocument_BsonRoundTrip_PreservesExactInt64CentsIsoDatesAndFields(
		string scenarioName,
		Type documentType,
		object originalDocument)
	{
		var bsonDocument = originalDocument.ToBsonDocument(documentType);

		AssertMonetaryAndDateBsonTypes(bsonDocument, scenarioName);

		var rawBytes = bsonDocument.ToBson();
		var deserialized = BsonSerializer.Deserialize(rawBytes, documentType);

		deserialized.Should().BeEquivalentTo(originalDocument, $"BSON round-trip for '{scenarioName}' must be lossless");
	}

	private static void AssertMonetaryAndDateBsonTypes(BsonDocument document, string scenarioName)
	{
		foreach (var element in document.Elements)
		{
			if (element.Value.IsBsonDocument)
			{
				AssertMonetaryAndDateBsonTypes(element.Value.AsBsonDocument, scenarioName);
				continue;
			}

			if (element.Value.IsBsonArray)
			{
				foreach (var item in element.Value.AsBsonArray)
				{
					if (item.IsBsonDocument)
					{
						AssertMonetaryAndDateBsonTypes(item.AsBsonDocument, scenarioName);
					}
				}

				continue;
			}

			if (element.Name.EndsWith("Cents", StringComparison.Ordinal))
			{
				element.Value.BsonType.Should().Be(
					BsonType.Int64,
					$"monetary field '{element.Name}' in '{scenarioName}' must persist as BsonType.Int64");
			}

			if (element.Name.EndsWith("Utc", StringComparison.Ordinal) && !element.Value.IsBsonNull)
			{
				element.Value.BsonType.Should().Be(
					BsonType.String,
					$"timestamp field '{element.Name}' in '{scenarioName}' must persist as ISO-8601 BsonType.String");
				DateTimeOffset.TryParse(element.Value.AsString, out _).Should().BeTrue();
			}
		}
	}
}
