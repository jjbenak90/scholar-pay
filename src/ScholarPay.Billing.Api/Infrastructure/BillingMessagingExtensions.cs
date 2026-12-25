using MassTransit;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using ScholarPay.Billing.Api.Consumers;

namespace ScholarPay.Billing.Api.Infrastructure;

public sealed class MessagingOptions
{
	public const string SectionName = "Messaging";
	public const int DefaultPollIntervalMs = 1000;
	public const int MinPollIntervalMs = 100;
	public const ushort DefaultRabbitMqPort = 5672;

	public const string DefaultRabbitMqVirtualHost = "/";

	public string RabbitMqHost { get; init; } = "localhost";
	public ushort RabbitMqPort { get; init; } = DefaultRabbitMqPort;
	public string RabbitMqVirtualHost { get; init; } = DefaultRabbitMqVirtualHost;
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

		var rabbitPort = ushort.TryParse(configuration["RABBITMQ_PORT"], out var envPort) && envPort > 0
			? envPort
			: (bound.RabbitMqPort > 0 ? bound.RabbitMqPort : MessagingOptions.DefaultRabbitMqPort);

		var options = new MessagingOptions
		{
			RabbitMqHost = ResolveSetting(configuration["RABBITMQ_HOST"], bound.RabbitMqHost),
			RabbitMqPort = rabbitPort,
			RabbitMqVirtualHost = ResolveSetting(configuration["RABBITMQ_VHOST"], bound.RabbitMqVirtualHost),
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
					cfg.Host(options.RabbitMqHost, options.RabbitMqPort, options.RabbitMqVirtualHost, host =>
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

		WrapMassTransitHostedServiceWithSingleFlightStop(services);
		services.AddHostedService<OutboxPublisherService>();
		return services;
	}

	private static void WrapMassTransitHostedServiceWithSingleFlightStop(IServiceCollection services)
	{
		var hostedDescriptors = services
			.Where(d => d.ServiceType == typeof(IHostedService)
				&& d.ImplementationType == typeof(MassTransitHostedService))
			.ToArray();

		if (hostedDescriptors.Length == 0)
		{
			return;
		}

		foreach (var descriptor in hostedDescriptors)
		{
			services.Remove(descriptor);
		}

		services.AddSingleton<MassTransitHostedService>();
		services.AddSingleton<IHostedService>(sp =>
			new SingleFlightMassTransitHostedService(sp.GetRequiredService<MassTransitHostedService>()));
	}

	private static string ResolveSetting(string? envOverride, string fallback) =>
		string.IsNullOrWhiteSpace(envOverride) ? fallback : envOverride.Trim();

	// Guards against MassTransitHostedService's non-atomic StopAsync flag (MassTransit #5175)
	// when WebApplicationFactory.DisposeAsync and HostApplicationLifetime trigger concurrent stops.
	private sealed class SingleFlightMassTransitHostedService(MassTransitHostedService inner)
		: IHostedService, IAsyncDisposable
	{
		private readonly Lock _stopLock = new();
		private Task? _stopTask;

		public Task StartAsync(CancellationToken cancellationToken) =>
			inner.StartAsync(cancellationToken);

		public Task StopAsync(CancellationToken cancellationToken)
		{
			lock (_stopLock)
			{
				_stopTask ??= inner.StopAsync(cancellationToken);
				return _stopTask;
			}
		}

		public async ValueTask DisposeAsync()
		{
			Task stopTask;
			lock (_stopLock)
			{
				_stopTask ??= inner.StopAsync(CancellationToken.None);
				stopTask = _stopTask;
			}

			await stopTask.ConfigureAwait(false);
			await inner.DisposeAsync().ConfigureAwait(false);
		}
	}
}
