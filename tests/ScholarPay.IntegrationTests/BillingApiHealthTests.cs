using System.Net;
using System.Net.Http.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using ScholarPay.Shared;
using Xunit;

namespace ScholarPay.IntegrationTests;

public sealed class BillingApiHealthTests(WebApplicationFactory<Program> factory)
	: IClassFixture<WebApplicationFactory<Program>>
{
	[Fact]
	public async Task GetHealth_ReturnsOkWithBillingServiceName()
	{
		using var configuredFactory = factory.WithWebHostBuilder(builder =>
		{
			builder.UseSetting("Mongo:SkipStartupInitialization", "true");
			builder.UseSetting("Mongo:ConnectionString", "mongodb://127.0.0.1:1");
			builder.UseSetting("Messaging:UseInMemoryTransport", "true");
			builder.UseSetting("Messaging:SkipOutboxPublisher", "true");
		});

		using var client = configuredFactory.CreateClient();

		var response = await client.GetAsync(new Uri("/health", UriKind.Relative));

		response.StatusCode.Should().Be(HttpStatusCode.OK);
		var payload = await response.Content.ReadFromJsonAsync<HealthPayload>();
		payload.Should().NotBeNull();
		payload!.Status.Should().Be("healthy");
		payload.Service.Should().Be(ServiceNames.BillingApi);
	}

	private sealed record HealthPayload(string Status, string Service);
}
