using ScholarPay.Payments.Worker.Services;
using ScholarPay.Shared;
using ScholarPay.Shared.Observability;

var builder = Host.CreateApplicationBuilder(args);
builder.AddScholarPayObservability(ServiceNames.PaymentsWorker);
builder.Services.AddGatewayHttpClient(builder.Configuration);

var host = builder.Build();

var logger = host.Services.GetRequiredService<ILogger<Program>>();
WorkerLog.HostInitialized(logger, ServiceNames.PaymentsWorker);

host.Run();

internal static partial class WorkerLog
{
	[LoggerMessage(Level = LogLevel.Information, Message = "{Service} host initialized.")]
	public static partial void HostInitialized(ILogger logger, string service);
}
