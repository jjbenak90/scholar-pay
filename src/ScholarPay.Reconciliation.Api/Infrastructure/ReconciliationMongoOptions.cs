namespace ScholarPay.Reconciliation.Api.Infrastructure;

public sealed class ReconciliationMongoOptions
{
	public const string SectionName = "Mongo";
	public const string DefaultConnectionString = "mongodb://localhost:27017/scholarpay_reconciliation?replicaSet=rs0&directConnection=true";
	public const string DefaultDatabaseName = "scholarpay_reconciliation";

	public string ConnectionString { get; init; } = DefaultConnectionString;
	public string DatabaseName { get; init; } = DefaultDatabaseName;
	public bool SkipStartupInitialization { get; init; }
}
