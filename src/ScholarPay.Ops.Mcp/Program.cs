using ModelContextProtocol.AspNetCore;
using ScholarPay.Ops.Mcp.Domain;
using ScholarPay.Ops.Mcp.Services;
using ScholarPay.Ops.Mcp.Services.Abstractions;
using ScholarPay.Shared;
using ScholarPay.Shared.Observability;
using ScholarPay.Shared.Security;

var useStdioTransport = args.Any(arg =>
	string.Equals(arg, OpsMcpConstants.StdioArgFlag, StringComparison.OrdinalIgnoreCase));

if (useStdioTransport)
{
	var stdioBuilder = Host.CreateApplicationBuilder(args);
	stdioBuilder.AddScholarPayObservability(ServiceNames.OpsMcp, logToStandardError: true);
	RegisterOpsMcpServices(stdioBuilder.Services, stdioBuilder.Configuration);
	stdioBuilder.Services
		.AddMcpServer()
		.WithToolsFromAssembly()
		.WithResourcesFromAssembly()
		.WithPromptsFromAssembly()
		.WithStdioServerTransport();

	using var stdioHost = stdioBuilder.Build();
	await stdioHost.RunAsync();
	return;
}

var builder = WebApplication.CreateBuilder(args);
builder.AddScholarPayObservability(ServiceNames.OpsMcp);
builder.Services.AddScholarPayApiHardening();
builder.Services.AddControllers();
RegisterOpsMcpServices(builder.Services, builder.Configuration);
builder.Services
	.AddMcpServer()
	.WithToolsFromAssembly()
	.WithResourcesFromAssembly()
	.WithPromptsFromAssembly()
	.WithHttpTransport();

var app = builder.Build();

app.UseScholarPayApiHardening();
app.MapControllers();
app.MapMcp(OpsMcpConstants.McpHttpEndpointPath);

await app.RunAsync();

static void RegisterOpsMcpServices(IServiceCollection services, IConfiguration configuration)
{
	var options = OpsMcpOptions.ResolveFromConfiguration(configuration);
	services.AddSingleton(options);
	services.AddSingleton(TimeProvider.System);
	services.AddSingleton<IDemoTokenProvider, DemoTokenProvider>();
	services.AddTransient<DemoTokenAuthHandler>();

	services.AddHttpClient(DemoTokenProvider.DemoTokenClientName, client =>
		{
			client.BaseAddress = new Uri($"{options.BillingApiBaseUrl}/");
		})
		.AddStandardResilienceHandler();

	services.AddHttpClient<IReconciliationOpsClient, ReconciliationOpsClient>(client =>
		{
			client.BaseAddress = new Uri($"{options.ReconciliationApiBaseUrl}/");
		})
		.AddHttpMessageHandler<DemoTokenAuthHandler>()
		.AddStandardResilienceHandler();

	services.AddHttpClient<IBillingOpsClient, BillingOpsClient>(client =>
		{
			client.BaseAddress = new Uri($"{options.BillingApiBaseUrl}/");
		})
		.AddHttpMessageHandler<DemoTokenAuthHandler>()
		.AddStandardResilienceHandler();
}
