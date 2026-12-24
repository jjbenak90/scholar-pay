using MassTransit;
using ScholarPay.Payments.Worker.Consumers;
using ScholarPay.Payments.Worker.Services;
using ScholarPay.Shared;
using ScholarPay.Shared.Observability;
using ScholarPay.Shared.Security;

const int BrokerRetryCount = 2;
const int BrokerRetryIntervalMs = 500;

var builder = Host.CreateApplicationBuilder(args);
builder.AddScholarPayObservability(ServiceNames.PaymentsWorker);
builder.Services.AddGatewayHttpClient(builder.Configuration);

var jwtBound = builder.Configuration.GetSection(JwtOptions.SectionName).Get<JwtOptions>() ?? new JwtOptions();
var envSigningKey = builder.Configuration["JWT_SIGNING_KEY"];
var jwtOptions = string.IsNullOrWhiteSpace(envSigningKey)
	? jwtBound
	: new JwtOptions
	{
		Issuer = jwtBound.Issuer,
		Audience = jwtBound.Audience,
		SigningKey = envSigningKey,
		TokenLifetimeMinutes = jwtBound.TokenLifetimeMinutes,
	};
builder.Services.AddSingleton(jwtOptions);
builder.Services.AddSingleton(new JwtTokenService(jwtOptions));

var autopayBound = builder.Configuration.GetSection(AutopaySchedulerOptions.SectionName).Get<AutopaySchedulerOptions>()
	?? new AutopaySchedulerOptions();
var envBillingUrl = builder.Configuration["BILLING_API_BASE_URL"];
var autopayOptions = new AutopaySchedulerOptions
{
	Enabled = autopayBound.Enabled,
	IntervalSeconds = autopayBound.IntervalSeconds,
	BillingApiBaseUrl = string.IsNullOrWhiteSpace(envBillingUrl)
		? autopayBound.BillingApiBaseUrl
		: envBillingUrl.Trim(),
};
builder.Services.AddSingleton(autopayOptions);
builder.Services.AddHttpClient(AutopaySchedulerService.BillingClientName, client =>
{
	client.BaseAddress = new Uri(autopayOptions.BillingApiBaseUrl, UriKind.Absolute);
});
builder.Services.AddHostedService<AutopaySchedulerService>();

var rabbitHost = ResolveConfig(builder.Configuration["RABBITMQ_HOST"], builder.Configuration["Messaging:RabbitMqHost"], "localhost");
var rabbitUser = ResolveConfig(builder.Configuration["RABBITMQ_USER"], builder.Configuration["Messaging:RabbitMqUser"], "guest");
var rabbitPass = ResolveConfig(builder.Configuration["RABBITMQ_PASS"], builder.Configuration["Messaging:RabbitMqPass"], "guest");

builder.Services.AddMassTransit(bus =>
{
	bus.SetKebabCaseEndpointNameFormatter();
	bus.AddConsumer<PaymentRequestedConsumer>(configurator =>
	{
		configurator.UseMessageRetry(retry =>
			retry.Interval(BrokerRetryCount, TimeSpan.FromMilliseconds(BrokerRetryIntervalMs)));
	});
	bus.AddConsumer<PaymentRequestedFaultConsumer>();

	bus.UsingRabbitMq((context, cfg) =>
	{
		cfg.Host(rabbitHost, "/", host =>
		{
			host.Username(rabbitUser);
			host.Password(rabbitPass);
		});

		cfg.ConfigureEndpoints(context);
	});
});

var host = builder.Build();

var logger = host.Services.GetRequiredService<ILogger<Program>>();
WorkerLog.HostInitialized(logger, ServiceNames.PaymentsWorker);

host.Run();

static string ResolveConfig(string? envValue, string? configValue, string fallback)
{
	if (!string.IsNullOrWhiteSpace(envValue))
	{
		return envValue.Trim();
	}

	if (!string.IsNullOrWhiteSpace(configValue))
	{
		return configValue.Trim();
	}

	return fallback;
}

internal static partial class WorkerLog
{
	[LoggerMessage(Level = LogLevel.Information, Message = "{Service} host initialized.")]
	public static partial void HostInitialized(ILogger logger, string service);
}
