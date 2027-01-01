using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace ScholarPay.Billing.Api.Infrastructure;

public sealed class BillingMongoStartupService(
	BillingMongoContext mongoContext,
	BillingDemoSeeder seeder,
	MongoOptions options,
	ILogger<BillingMongoStartupService> logger) : IHostedService
{
	public async Task StartAsync(CancellationToken cancellationToken)
	{
		if (options.SkipStartupInitialization)
		{
			BillingInfraLog.MongoStartupSkipped(logger);
			return;
		}

		await mongoContext.EnsureIndexesAsync(cancellationToken);
		await seeder.SeedAsync(cancellationToken);
		BillingInfraLog.MongoStartupCompleted(logger, options.DatabaseName);
	}

	public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}

internal static partial class BillingInfraLog
{
	[LoggerMessage(Level = LogLevel.Information, Message = "MongoDB startup initialization skipped by configuration.")]
	public static partial void MongoStartupSkipped(ILogger logger);

	[LoggerMessage(Level = LogLevel.Information, Message = "MongoDB indexes and seed check completed for database {DatabaseName}.")]
	public static partial void MongoStartupCompleted(ILogger logger, string databaseName);

	[LoggerMessage(Level = LogLevel.Information, Message = "Billing demo seed skipped; found {InstitutionCount} existing institutions.")]
	public static partial void DemoDataAlreadySeeded(ILogger logger, long institutionCount);

	[LoggerMessage(
		Level = LogLevel.Information,
		Message = "Seeded Billing demo data: {InstitutionCount} institutions, {PlanCount} plans, {EnrollmentCount} enrollments.")]
	public static partial void DemoDataSeeded(ILogger logger, int institutionCount, int planCount, int enrollmentCount);
}
