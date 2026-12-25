using System.Text.Json;
using FluentAssertions;
using MassTransit;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using MongoDB.Driver;
using ScholarPay.Reconciliation.Api.Infrastructure;
using ScholarPay.Reconciliation.Api.Services;
using ScholarPay.Shared.Contracts;
using ScholarPay.Shared.Security;
using Xunit;

namespace ScholarPay.UnitTests.Reconciliation;

public sealed class ReconciliationInfrastructureAndWebhookGuardTests
{
	private const string TestWebhookSecret = "ScholarPay-UnitTest-WebhookSecret-2026!";
	private static readonly JsonSerializerOptions SerializerOptions = new(JsonSerializerDefaults.Web);

	[Theory]
	[InlineData(true, null, null, null, null, null, "localhost", 5672, "/", "guest", "guest")]
	[InlineData(false, "rmq.internal", "5679", "/edu", "svc-rec", "s3cr3t", "rmq.internal", 5679, "/edu", "svc-rec", "s3cr3t")]
	[InlineData(false, "  rmq-env  ", "5680", " /prod ", " env-user ", " env-pass ", "rmq-env", 5680, "/prod", "env-user", "env-pass")]
	[InlineData(false, null, "0", null, null, null, "localhost", 5672, "/", "guest", "guest")]
	[InlineData(false, null, "not-a-port", null, null, null, "localhost", 5672, "/", "guest", "guest")]
	public void AddReconciliationMessaging_ConfigurationMatrix_ResolvesOptionsAndWrapsSingleFlightHostedService(
		bool useInMemory,
		string? envHost,
		string? envPort,
		string? envVhost,
		string? envUser,
		string? envPass,
		string expectedHost,
		ushort expectedPort,
		string expectedVhost,
		string expectedUser,
		string expectedPass)
	{
		var configData = new Dictionary<string, string?>
		{
			["Messaging:UseInMemoryTransport"] = useInMemory ? "true" : "false",
			["RABBITMQ_HOST"] = envHost,
			["RABBITMQ_PORT"] = envPort,
			["RABBITMQ_VHOST"] = envVhost,
			["RABBITMQ_USER"] = envUser,
			["RABBITMQ_PASS"] = envPass,
		};

		var configuration = new ConfigurationBuilder()
			.AddInMemoryCollection(configData)
			.Build();

		var services = new ServiceCollection();
		services.AddLogging();
		services.AddReconciliationMessaging(configuration);

		using var provider = services.BuildServiceProvider();
		var options = provider.GetRequiredService<ReconciliationMessagingOptions>();

		options.UseInMemoryTransport.Should().Be(useInMemory);
		options.RabbitMqHost.Should().Be(expectedHost);
		options.RabbitMqPort.Should().Be(expectedPort);
		options.RabbitMqVirtualHost.Should().Be(expectedVhost);
		options.RabbitMqUser.Should().Be(expectedUser);
		options.RabbitMqPass.Should().Be(expectedPass);

		var hostedServices = services
			.Where(d => d.ServiceType == typeof(IHostedService))
			.ToList();
		hostedServices.Should().NotContain(d => d.ImplementationType == typeof(MassTransitHostedService));
		services.Should().Contain(d => d.ServiceType == typeof(MassTransitHostedService));
	}

	[Theory]
	[InlineData(null, null, null, ReconciliationMongoOptions.DefaultConnectionString, ReconciliationMongoOptions.DefaultDatabaseName)]
	[InlineData("mongodb://cfg:27017", "custom_rec_db", null, "mongodb://cfg:27017", "custom_rec_db")]
	[InlineData("mongodb://cfg:27017", "custom_rec_db", "mongodb://env-override:27017", "mongodb://env-override:27017", "custom_rec_db")]
	public async Task AddReconciliationMongo_OptionsAndSkipStartup_ResolvesOverridesAndSkipsIndexInit(
		string? cfgConn,
		string? cfgDb,
		string? envConn,
		string expectedConn,
		string expectedDb)
	{
		var configData = new Dictionary<string, string?>
		{
			["Mongo:SkipStartupInitialization"] = "true",
		};
		if (cfgConn is not null)
		{
			configData["Mongo:ConnectionString"] = cfgConn;
		}
		if (cfgDb is not null)
		{
			configData["Mongo:DatabaseName"] = cfgDb;
		}
		if (envConn is not null)
		{
			configData["MONGO_CONNECTION_STRING"] = envConn;
		}

		var configuration = new ConfigurationBuilder()
			.AddInMemoryCollection(configData)
			.Build();

		var services = new ServiceCollection();
		services.AddSingleton<IConfiguration>(configuration);
		services.AddLogging();
		services.AddReconciliationMongo(configuration);

		using var provider = services.BuildServiceProvider();
		var options = provider.GetRequiredService<ReconciliationMongoOptions>();
		options.ConnectionString.Should().Be(expectedConn);
		options.DatabaseName.Should().Be(expectedDb);
		options.SkipStartupInitialization.Should().BeTrue();

		var startup = provider.GetServices<IHostedService>()
			.OfType<ReconciliationMongoStartupService>()
			.Single();

		await startup.StartAsync(CancellationToken.None);
		await startup.StopAsync(CancellationToken.None);
	}

	[Theory]
	[InlineData("missing-header", null)]
	[InlineData("empty-header", "")]
	[InlineData("missing-prefix", "deadbeef")]
	[InlineData("wrong-secret-signature", "sha256=0000000000000000000000000000000000000000000000000000000000000000")]
	public async Task WebhookIngestionService_InvalidHmacSignature_FailsBeforeTouchingMongoOrBroker(
		string scenario,
		string? signatureHeader)
	{
		var service = CreateWebhookService();
		var body = MakeSettlementJson("WHK-SIG-1", "PAY-SIG-1", 84_450);

		var result = await service.IngestSettlementWebhookAsync(body, signatureHeader);

		result.Status.Should().Be(WebhookIngestionStatus.InvalidSignature, scenario);
		result.Record.Should().BeNull();
		result.ErrorMessage.Should().Contain(HeaderNames.WebhookSignature);
	}

	[Theory]
	[InlineData("malformed-json", "{not-json")]
	[InlineData("zero-amount", """{"webhookId":"WHK-1","gatewayTransactionId":"GW-1","paymentId":"PAY-1","institutionId":"INST-1","settledAmountCents":0,"currency":"USD","status":"Settled","settledAtUtc":"2026-12-25T12:00:00Z"}""")]
	[InlineData("negative-amount", """{"webhookId":"WHK-2","gatewayTransactionId":"GW-2","paymentId":"PAY-2","institutionId":"INST-1","settledAmountCents":-500,"currency":"USD","status":"Settled","settledAtUtc":"2026-12-25T12:00:00Z"}""")]
	[InlineData("blank-payment-id", """{"webhookId":"WHK-3","gatewayTransactionId":"GW-3","paymentId":"   ","institutionId":"INST-1","settledAmountCents":1000,"currency":"USD","status":"Settled","settledAtUtc":"2026-12-25T12:00:00Z"}""")]
	[InlineData("raw-pan-in-notes", """{"webhookId":"WHK-4","gatewayTransactionId":"GW-4","paymentId":"PAY-4","institutionId":"INST-1","settledAmountCents":1000,"currency":"USD","status":"Settled","settledAtUtc":"2026-12-25T12:00:00Z","processorNotes":"4111-1111-1111-4242"}""")]
	public async Task WebhookIngestionService_ValidSignatureInvalidPayload_FailsBeforeTouchingMongoOrBroker(
		string scenario,
		string rawBody)
	{
		var service = CreateWebhookService();
		var validSignature = WebhookSigner.ComputeSignature(rawBody, TestWebhookSecret);

		var result = await service.IngestSettlementWebhookAsync(rawBody, validSignature);

		result.Status.Should().Be(WebhookIngestionStatus.InvalidPayload, scenario);
		result.Record.Should().BeNull();
		result.ErrorMessage.Should().NotBeNullOrWhiteSpace();
	}

	private static WebhookIngestionService CreateWebhookService()
	{
		var mongoClient = new MongoClient("mongodb://127.0.0.1:27017");
		var mongoContext = new ReconciliationMongoContext(mongoClient, new ReconciliationMongoOptions());

		return new WebhookIngestionService(
			mongoContext,
			publishEndpoint: null!,
			new WebhookVerificationOptions { Secret = TestWebhookSecret },
			NullLogger<WebhookIngestionService>.Instance);
	}

	private static string MakeSettlementJson(string webhookId, string paymentId, long settledAmountCents) =>
		JsonSerializer.Serialize(
			new GatewaySettlementWebhook(
				WebhookId: webhookId,
				GatewayTransactionId: $"GW-{webhookId}",
				PaymentId: paymentId,
				InstitutionId: "INST-K12-LINCOLN",
				SettledAmountCents: settledAmountCents,
				Currency: CurrencyCodes.Usd,
				Status: "Settled",
				SettledAtUtc: DateTimeOffset.UtcNow),
			SerializerOptions);
}
