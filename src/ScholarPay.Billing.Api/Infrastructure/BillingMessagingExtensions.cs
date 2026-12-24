using MassTransit;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using ScholarPay.Billing.Api.Consumers;

namespace ScholarPay.Billing.Api.Infrastructure;

public sealed class MessagingOptions
{
	public const string SectionName = "Messaging";
	public const int DefaultPollIntervalMs = 1000;
	public const int MinPollIntervalMs = 100;

	public string RabbitMqHost { get; init; } = "localhost";
	public string RabbitMqUser { get; init; } = "guest";
	public string RabbitMqPass { get; init; } = "guest";
	public bool UseInMemoryTransport { get; init; }
	public bool SkipOutboxPublisher { get; init; }
	public int OutboxPollIntervalMs { get; init; } = DefaultPollIntervalMs;
}

public static class BillingMessagingExtensions
{
	public static IServiceCollection AddBillingMessaging(
		this IServiceCollection services,
		IConfiguration configuration)
	{
		ArgumentNullException.ThrowIfNull(services);
		ArgumentNullException.ThrowIfNull(configuration);

		var bound = configuration.GetSection(MessagingOptions.SectionName).Get<MessagingOptions>()
			?? new MessagingOptions();

		var options = new MessagingOptions
		{
			RabbitMqHost = ResolveSetting(configuration["RABBITMQ_HOST"], bound.RabbitMqHost),
			RabbitMqUser = ResolveSetting(configuration["RABBITMQ_USER"], bound.RabbitMqUser),
			RabbitMqPass = ResolveSetting(configuration["RABBITMQ_PASS"], bound.RabbitMqPass),
			UseInMemoryTransport = bound.UseInMemoryTransport,
			SkipOutboxPublisher = bound.SkipOutboxPublisher,
			OutboxPollIntervalMs = Math.Max(MessagingOptions.MinPollIntervalMs, bound.OutboxPollIntervalMs),
		};

		services.AddSingleton(options);

		services.AddMassTransit(bus =>
		{
			bus.SetKebabCaseEndpointNameFormatter();
			bus.AddConsumer<PaymentSucceededConsumer>();
			bus.AddConsumer<PaymentFailedConsumer>();
			bus.AddConsumer<PaymentReplayRequestedConsumer>();

			if (options.UseInMemoryTransport)
			{
				bus.UsingInMemory((context, cfg) => cfg.ConfigureEndpoints(context));
			}
			else
			{
				bus.UsingRabbitMq((context, cfg) =>
				{
					cfg.Host(options.RabbitMqHost, "/", host =>
					{
						host.Username(options.RabbitMqUser);
						host.Password(options.RabbitMqPass);
					});

					cfg.ConfigureEndpoints(context);
				});
			}
		});

		if (options.UseInMemoryTransport)
		{
			services.AddOptions<MassTransitHostOptions>()
				.Configure(hostOptions => hostOptions.WaitUntilStarted = true);
		}

		services.AddHostedService<OutboxPublisherService>();
		return services;
	}

	private static string ResolveSetting(string? envOverride, string fallback) =>
		string.IsNullOrWhiteSpace(envOverride) ? fallback : envOverride.Trim();
}
