using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using MongoDB.Bson.Serialization.Serializers;
using MongoDB.Driver;
using ScholarPay.Reconciliation.Api.Domain;

namespace ScholarPay.Reconciliation.Api.Infrastructure;

public sealed class ReconciliationMongoContext
{
	private static int _bsonConfigured;

	public IMongoClient Client { get; }
	public IMongoDatabase Database { get; }

	public IMongoCollection<LedgerEntry> LedgerEntries =>
		Database.GetCollection<LedgerEntry>(ReconciliationCollectionNames.LedgerEntries);

	public IMongoCollection<GatewaySettlementRecord> GatewaySettlements =>
		Database.GetCollection<GatewaySettlementRecord>(ReconciliationCollectionNames.GatewaySettlements);

	public IMongoCollection<ReconciliationExceptionRecord> Exceptions =>
		Database.GetCollection<ReconciliationExceptionRecord>(ReconciliationCollectionNames.Exceptions);

	public IMongoCollection<AuditEntry> AuditEntries =>
		Database.GetCollection<AuditEntry>(ReconciliationCollectionNames.AuditEntries);

	public ReconciliationMongoContext(IMongoClient client, ReconciliationMongoOptions options)
	{
		ArgumentNullException.ThrowIfNull(client);
		ArgumentNullException.ThrowIfNull(options);
		ArgumentException.ThrowIfNullOrWhiteSpace(options.DatabaseName);

		EnsureBsonConfigured();

		Client = client;
		Database = client.GetDatabase(options.DatabaseName);
	}

	public async Task EnsureIndexesAsync(CancellationToken cancellationToken = default)
	{
		await LedgerEntries.Indexes.CreateOneAsync(
			new CreateIndexModel<LedgerEntry>(
				Builders<LedgerEntry>.IndexKeys
					.Ascending(e => e.Status)
					.Descending(e => e.RecordedAtUtc),
				new CreateIndexOptions { Name = "ix_ledger_status_recorded" }),
			cancellationToken: cancellationToken);

		await GatewaySettlements.Indexes.CreateOneAsync(
			new CreateIndexModel<GatewaySettlementRecord>(
				Builders<GatewaySettlementRecord>.IndexKeys
					.Ascending(s => s.PaymentId)
					.Ascending(s => s.ReceivedAtUtc),
				new CreateIndexOptions { Name = "ix_settlements_payment_received" }),
			cancellationToken: cancellationToken);

		await Exceptions.Indexes.CreateManyAsync(
			[
				new CreateIndexModel<ReconciliationExceptionRecord>(
					Builders<ReconciliationExceptionRecord>.IndexKeys.Ascending(e => e.DeduplicationKey),
					new CreateIndexOptions { Name = "ux_exceptions_dedup_key", Unique = true }),
				new CreateIndexModel<ReconciliationExceptionRecord>(
					Builders<ReconciliationExceptionRecord>.IndexKeys
						.Ascending(e => e.Status)
						.Descending(e => e.RaisedAtUtc),
					new CreateIndexOptions { Name = "ix_exceptions_status_raised" }),
				new CreateIndexModel<ReconciliationExceptionRecord>(
					Builders<ReconciliationExceptionRecord>.IndexKeys.Ascending(e => e.PaymentId),
					new CreateIndexOptions { Name = "ix_exceptions_payment" }),
			],
			cancellationToken);

		await AuditEntries.Indexes.CreateManyAsync(
			[
				new CreateIndexModel<AuditEntry>(
					Builders<AuditEntry>.IndexKeys.Descending(a => a.OccurredAtUtc),
					new CreateIndexOptions { Name = "ix_audit_occurred_desc" }),
				new CreateIndexModel<AuditEntry>(
					Builders<AuditEntry>.IndexKeys.Ascending(a => a.PaymentId),
					new CreateIndexOptions { Name = "ix_audit_payment" }),
			],
			cancellationToken);
	}

	public static void EnsureBsonConfigured()
	{
		if (Interlocked.Exchange(ref _bsonConfigured, 1) == 1)
		{
			return;
		}

		BsonSerializer.TryRegisterSerializer(new DateTimeOffsetSerializer(BsonType.String));

		if (!BsonClassMap.IsClassMapRegistered(typeof(LedgerEntry)))
		{
			BsonClassMap.RegisterClassMap<LedgerEntry>(map =>
			{
				map.AutoMap();
				map.MapIdMember(e => e.PaymentId);
			});
		}

		if (!BsonClassMap.IsClassMapRegistered(typeof(GatewaySettlementRecord)))
		{
			BsonClassMap.RegisterClassMap<GatewaySettlementRecord>(map =>
			{
				map.AutoMap();
				map.MapIdMember(s => s.WebhookId);
			});
		}
	}
}
