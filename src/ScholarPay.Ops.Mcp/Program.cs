using ModelContextProtocol.AspNetCore;
using ScholarPay.Shared;
using ScholarPay.Shared.Observability;
using ScholarPay.Shared.Security;

const string McpHttpEndpointPath = "/mcp";
const string StdioArgFlag = "--stdio";

var useStdioTransport = args.Any(arg =>
	string.Equals(arg, StdioArgFlag, StringComparison.OrdinalIgnoreCase));

if (useStdioTransport)
{
	var stdioBuilder = Host.CreateApplicationBuilder(args);
	stdioBuilder.AddScholarPayObservability(ServiceNames.OpsMcp, logToStandardError: true);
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
builder.Services
	.AddMcpServer()
	.WithToolsFromAssembly()
	.WithResourcesFromAssembly()
	.WithPromptsFromAssembly()
	.WithHttpTransport();

var app = builder.Build();

app.UseScholarPayApiHardening();
app.MapControllers();
app.MapMcp(McpHttpEndpointPath);

await app.RunAsync();
