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
