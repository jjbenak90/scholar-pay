using ScholarPay.Shared;

var builder = Host.CreateApplicationBuilder(args);
var host = builder.Build();

var logger = host.Services.GetRequiredService<ILogger<Program>>();
WorkerLog.HostInitialized(logger, ServiceNames.PaymentsWorker);

host.Run();

internal static partial class WorkerLog
{
	[LoggerMessage(Level = LogLevel.Information, Message = "{Service} host initialized.")]
	public static partial void HostInitialized(ILogger logger, string service);
}
