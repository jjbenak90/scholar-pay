using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using MongoDB.Bson.Serialization.Serializers;
using MongoDB.Driver;
using ScholarPay.Billing.Api.Domain;

namespace ScholarPay.Billing.Api.Infrastructure;

public static class BillingCollectionNames
{
	public const string Institutions = "institutions";
	public const string PaymentPlans = "payment_plans";
	public const string Enrollments = "enrollments";
	public const string PaymentMethods = "payment_methods";
	public const string Payments = "payments";
	public const string IdempotencyRecords = "idempotency_records";
	public const string OutboxMessages = "outbox_messages";
}

public sealed class BillingMongoContext
{
	private static int _serializersRegistered;

	public IMongoClient Client { get; }
	public IMongoDatabase Database { get; }

	public IMongoCollection<Institution> Institutions =>
		Database.GetCollection<Institution>(BillingCollectionNames.Institutions);

	public IMongoCollection<PaymentPlanTemplate> PaymentPlans =>
		Database.GetCollection<PaymentPlanTemplate>(BillingCollectionNames.PaymentPlans);

	public IMongoCollection<StudentEnrollment> Enrollments =>
		Database.GetCollection<StudentEnrollment>(BillingCollectionNames.Enrollments);

	public IMongoCollection<TokenizedPaymentMethod> PaymentMethods =>
		Database.GetCollection<TokenizedPaymentMethod>(BillingCollectionNames.PaymentMethods);

	public IMongoCollection<PaymentRecord> Payments =>
		Database.GetCollection<PaymentRecord>(BillingCollectionNames.Payments);

	public IMongoCollection<IdempotencyRecord> IdempotencyRecords =>
		Database.GetCollection<IdempotencyRecord>(BillingCollectionNames.IdempotencyRecords);

	public IMongoCollection<OutboxMessage> OutboxMessages =>
		Database.GetCollection<OutboxMessage>(BillingCollectionNames.OutboxMessages);

	public BillingMongoContext(IMongoClient client, MongoOptions options)
	{
		ArgumentNullException.ThrowIfNull(client);
		ArgumentNullException.ThrowIfNull(options);
		ArgumentException.ThrowIfNullOrWhiteSpace(options.DatabaseName);

		EnsureBsonSerializersRegistered();

		Client = client;
		Database = client.GetDatabase(options.DatabaseName);
	}

	public async Task EnsureIndexesAsync(CancellationToken cancellationToken = default)
	{
		await IdempotencyRecords.Indexes.CreateManyAsync(
			[
				new CreateIndexModel<IdempotencyRecord>(
					Builders<IdempotencyRecord>.IndexKeys
						.Ascending(r => r.PayerId)
						.Ascending(r => r.IdempotencyKey),
					new CreateIndexOptions { Name = "ux_idempotency_payer_key", Unique = true }),
				new CreateIndexModel<IdempotencyRecord>(
					Builders<IdempotencyRecord>.IndexKeys
						.Ascending(r => r.PayerId)
						.Ascending(r => r.IdempotencyKey)
						.Ascending(r => r.RequestHash),
					new CreateIndexOptions { Name = "ux_idempotency_payer_key_hash", Unique = true }),
			],
			cancellationToken);

		await OutboxMessages.Indexes.CreateOneAsync(
			new CreateIndexModel<OutboxMessage>(
				Builders<OutboxMessage>.IndexKeys
					.Ascending(m => m.PublishedAtUtc)
					.Ascending(m => m.DeadLetteredAtUtc)
					.Ascending(m => m.CreatedAtUtc),
				new CreateIndexOptions { Name = "ix_outbox_unpublished" }),
			cancellationToken: cancellationToken);

		await Payments.Indexes.CreateManyAsync(
			[
				new CreateIndexModel<PaymentRecord>(
					Builders<PaymentRecord>.IndexKeys
						.Ascending(p => p.EnrollmentId)
						.Ascending(p => p.InstallmentNumber),
					new CreateIndexOptions { Name = "ix_payments_enrollment_installment" }),
				new CreateIndexModel<PaymentRecord>(
					Builders<PaymentRecord>.IndexKeys.Descending(p => p.CreatedAtUtc),
					new CreateIndexOptions { Name = "ix_payments_created_desc" }),
			],
			cancellationToken);

		await Enrollments.Indexes.CreateManyAsync(
			[
				new CreateIndexModel<StudentEnrollment>(
					Builders<StudentEnrollment>.IndexKeys.Ascending(e => e.PayerId),
					new CreateIndexOptions { Name = "ix_enrollments_payer" }),
				new CreateIndexModel<StudentEnrollment>(
					Builders<StudentEnrollment>.IndexKeys.Ascending(e => e.InstitutionId),
					new CreateIndexOptions { Name = "ix_enrollments_institution" }),
			],
			cancellationToken);

		await PaymentMethods.Indexes.CreateOneAsync(
			new CreateIndexModel<TokenizedPaymentMethod>(
				Builders<TokenizedPaymentMethod>.IndexKeys
					.Ascending(m => m.PayerId)
					.Ascending(m => m.Token),
				new CreateIndexOptions { Name = "ux_payment_methods_payer_token", Unique = true }),
			cancellationToken: cancellationToken);
	}

	private static void EnsureBsonSerializersRegistered()
	{
		if (Interlocked.Exchange(ref _serializersRegistered, 1) == 1)
		{
			return;
		}

		BsonSerializer.TryRegisterSerializer(new DateTimeOffsetSerializer(BsonType.String));
	}
}
