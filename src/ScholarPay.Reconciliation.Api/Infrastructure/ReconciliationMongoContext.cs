using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using MongoDB.Bson.Serialization.Serializers;
using MongoDB.Driver;
using ScholarPay.Reconciliation.Api.Domain;

namespace ScholarPay.Reconciliation.Api.Infrastructure;

public static class ReconciliationCollectionNames
{
	public const string LedgerEntries = "ledger_entries";
	public const string GatewaySettlements = "gateway_settlements";
	public const string Exceptions = "reconciliation_exceptions";
	public const string AuditEntries = "audit_entries";
}

public sealed class ReconciliationMongoOptions
{
	public const string SectionName = "Mongo";
	public const string DefaultConnectionString = "mongodb://localhost:27017/scholarpay_reconciliation?replicaSet=rs0&directConnection=true";
	public const string DefaultDatabaseName = "scholarpay_reconciliation";

	public string ConnectionString { get; init; } = DefaultConnectionString;
	public string DatabaseName { get; init; } = DefaultDatabaseName;
	public bool SkipStartupInitialization { get; init; }
}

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

public sealed class ReconciliationMongoStartupService(
	ReconciliationMongoContext mongoContext,
	ReconciliationMongoOptions options,
	ILogger<ReconciliationMongoStartupService> logger) : IHostedService
{
	public async Task StartAsync(CancellationToken cancellationToken)
	{
		if (options.SkipStartupInitialization)
		{
			ReconciliationInfraLog.MongoStartupSkipped(logger);
			return;
		}

		await mongoContext.EnsureIndexesAsync(cancellationToken);
		ReconciliationInfraLog.MongoStartupCompleted(logger, options.DatabaseName);
	}

	public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}

public static class ReconciliationMongoServiceCollectionExtensions
{
	public static IServiceCollection AddReconciliationMongo(
		this IServiceCollection services,
		IConfiguration configuration)
	{
		ArgumentNullException.ThrowIfNull(services);
		ArgumentNullException.ThrowIfNull(configuration);

		services.AddSingleton(sp =>
		{
			var liveConfiguration = sp.GetRequiredService<IConfiguration>();
			var bound = liveConfiguration
				.GetSection(ReconciliationMongoOptions.SectionName)
				.Get<ReconciliationMongoOptions>()
				?? new ReconciliationMongoOptions();
			var envConnectionString = liveConfiguration["MONGO_CONNECTION_STRING"];

			if (string.IsNullOrWhiteSpace(envConnectionString))
			{
				return bound;
			}

			return new ReconciliationMongoOptions
			{
				ConnectionString = envConnectionString,
				DatabaseName = bound.DatabaseName,
				SkipStartupInitialization = bound.SkipStartupInitialization,
			};
		});

		services.AddSingleton<IMongoClient>(sp =>
			new MongoClient(sp.GetRequiredService<ReconciliationMongoOptions>().ConnectionString));
		services.AddSingleton<ReconciliationMongoContext>();
		services.AddHostedService<ReconciliationMongoStartupService>();

		return services;
	}
}

internal static partial class ReconciliationInfraLog
{
	[LoggerMessage(Level = LogLevel.Information, Message = "Reconciliation MongoDB startup initialization skipped by configuration.")]
	public static partial void MongoStartupSkipped(ILogger logger);

	[LoggerMessage(Level = LogLevel.Information, Message = "Reconciliation MongoDB indexes verified for database {DatabaseName}.")]
	public static partial void MongoStartupCompleted(ILogger logger, string databaseName);
}
