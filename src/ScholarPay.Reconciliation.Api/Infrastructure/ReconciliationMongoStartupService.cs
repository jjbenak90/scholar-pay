using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace ScholarPay.Reconciliation.Api.Infrastructure;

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

internal static partial class ReconciliationInfraLog
{
	[LoggerMessage(Level = LogLevel.Information, Message = "Reconciliation MongoDB startup initialization skipped by configuration.")]
	public static partial void MongoStartupSkipped(ILogger logger);

	[LoggerMessage(Level = LogLevel.Information, Message = "Reconciliation MongoDB indexes verified for database {DatabaseName}.")]
	public static partial void MongoStartupCompleted(ILogger logger, string databaseName);
}
