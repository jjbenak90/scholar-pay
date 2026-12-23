using System.Net;
using System.Net.Http.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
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
			builder.ConfigureAppConfiguration((_, config) =>
			{
				config.AddInMemoryCollection(new Dictionary<string, string?>
				{
					["Mongo:SkipStartupInitialization"] = "true",
				});
			});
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
