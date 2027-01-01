using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Driver;

namespace ScholarPay.Billing.Api.Infrastructure;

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
