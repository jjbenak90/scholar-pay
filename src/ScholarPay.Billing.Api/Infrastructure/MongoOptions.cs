namespace ScholarPay.Billing.Api.Infrastructure;

public sealed class MongoOptions
{
	public const string SectionName = "Mongo";
	public const string DefaultConnectionString = "mongodb://localhost:27017/scholarpay?replicaSet=rs0&directConnection=true";
	public const string DefaultDatabaseName = "scholarpay_billing";

	public string ConnectionString { get; init; } = DefaultConnectionString;
	public string DatabaseName { get; init; } = DefaultDatabaseName;
	public bool SkipStartupInitialization { get; init; }
}
