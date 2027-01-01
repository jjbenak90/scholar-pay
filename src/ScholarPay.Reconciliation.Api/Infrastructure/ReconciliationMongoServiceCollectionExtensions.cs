using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Driver;

namespace ScholarPay.Reconciliation.Api.Infrastructure;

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
