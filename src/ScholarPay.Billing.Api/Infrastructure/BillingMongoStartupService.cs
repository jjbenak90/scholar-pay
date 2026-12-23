using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using MongoDB.Driver;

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

public static class BillingMongoServiceCollectionExtensions
{
	public static IServiceCollection AddBillingMongo(
		this IServiceCollection services,
		IConfiguration configuration)
	{
		ArgumentNullException.ThrowIfNull(services);
		ArgumentNullException.ThrowIfNull(configuration);

		services.AddSingleton(sp =>
		{
			var liveConfiguration = sp.GetRequiredService<IConfiguration>();
			var bound = liveConfiguration.GetSection(MongoOptions.SectionName).Get<MongoOptions>() ?? new MongoOptions();
			var envConnectionString = liveConfiguration["MONGO_CONNECTION_STRING"];

			if (string.IsNullOrWhiteSpace(envConnectionString))
			{
				return bound;
			}

			return new MongoOptions
			{
				ConnectionString = envConnectionString,
				DatabaseName = bound.DatabaseName,
				SkipStartupInitialization = bound.SkipStartupInitialization,
			};
		});

		services.AddSingleton<IMongoClient>(sp =>
			new MongoClient(sp.GetRequiredService<MongoOptions>().ConnectionString));
		services.AddSingleton<BillingMongoContext>();
		services.AddSingleton<BillingDemoSeeder>();
		services.AddHostedService<BillingMongoStartupService>();

		return services;
	}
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
