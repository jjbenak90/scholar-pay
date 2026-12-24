using System.Net;
using System.Net.Http.Json;
using System.Text;
using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Testing;
using ScholarPay.Shared;
using ScholarPay.Shared.Security;
using Xunit;

namespace ScholarPay.IntegrationTests;

[Trait("Category", "Integration")]
[Trait("Category", "Security")]
public sealed class BillingApiHealthTests(WebApplicationFactory<Program> factory)
	: IClassFixture<WebApplicationFactory<Program>>
{
	private const string SentinelSecretPassword = "SuperSecretMongoPassword2026";

	[Fact]
	public async Task GetHealth_Returns200WithBillingServiceNameAndSecurityHeaders()
	{
		using var configuredFactory = CreateUnreachableMongoFactory();
		using var client = configuredFactory.CreateClient();

		var response = await client.GetAsync(new Uri("/health", UriKind.Relative));

		response.StatusCode.Should().Be(HttpStatusCode.OK);
		AssertSecurityHeaders(response);

		var payload = await response.Content.ReadFromJsonAsync<HealthPayload>();
		payload.Should().NotBeNull();
		payload!.Status.Should().Be("healthy");
		payload.Service.Should().Be(ServiceNames.BillingApi);
	}

	[Fact]
	public async Task GetReadiness_WhenMongoUnreachable_Returns503ProblemDetailsWithoutLeakingConnectionStringOrSecrets()
	{
		using var configuredFactory = CreateUnreachableMongoFactory();
		using var client = configuredFactory.CreateClient();

		var response = await client.GetAsync(new Uri("/health/ready", UriKind.Relative));

		response.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
		AssertSecurityHeaders(response);
		response.Content.Headers.ContentType?.MediaType.Should().Be("application/problem+json");

		var rawBody = await response.Content.ReadAsStringAsync();
		rawBody.Should().NotContain(SentinelSecretPassword);
		rawBody.Should().NotContain("mongodb://");
		rawBody.Should().NotContain("StackTrace");

		var problem = await response.Content.ReadFromJsonAsync<ProblemDetails>();
		problem.Should().NotBeNull();
		problem!.Status.Should().Be((int)HttpStatusCode.ServiceUnavailable);
		problem.Title.Should().Be("Service dependency unavailable");
		problem.Extensions.Should().ContainKey("traceId");
	}

	public static TheoryData<string, string, HttpStatusCode> AdversarialPayloadCases()
	{
		var oversizedBody = "{\"role\":\"" + new string('a', (int)ApiHardeningExtensions.MaxRequestBodySizeBytes + 64) + "\"}";
		var deeplyNestedJson = new string('{', 128) + "\"role\":\"Family\"" + new string('}', 128);

		return new TheoryData<string, string, HttpStatusCode>
		{
			{ "oversized-over-1mb-payload", oversizedBody, HttpStatusCode.RequestEntityTooLarge },
			{ "deeply-nested-json-dos", deeplyNestedJson, HttpStatusCode.BadRequest },
			{ "malformed-truncated-json", "{\"role\":\"Family\"", HttpStatusCode.BadRequest },
		};
	}

	[Theory]
	[MemberData(nameof(AdversarialPayloadCases))]
	public async Task ApiHardening_OversizedOrMalformedPayloads_RejectedSafelyWithProblemDetailsAndSecurityHeaders(
		string scenarioName,
		string rawJsonBody,
		HttpStatusCode expectedStatus)
	{
		using var configuredFactory = CreateUnreachableMongoFactory();
		using var client = configuredFactory.CreateClient();

		using var content = new StringContent(rawJsonBody, Encoding.UTF8, "application/json");
		var response = await client.PostAsync(new Uri("/api/auth/demo-token", UriKind.Relative), content);

		response.StatusCode.Should().Be(expectedStatus, scenarioName);
		AssertSecurityHeaders(response);

		var body = await response.Content.ReadAsStringAsync();
		body.Should().NotContain("StackTrace", scenarioName);
		body.Should().NotContain(SentinelSecretPassword, scenarioName);
	}

	private WebApplicationFactory<Program> CreateUnreachableMongoFactory() =>
		factory.WithWebHostBuilder(builder =>
		{
			builder.UseSetting("Mongo:SkipStartupInitialization", "true");
			builder.UseSetting(
				"Mongo:ConnectionString",
				$"mongodb://admin:{SentinelSecretPassword}@127.0.0.1:1/scholarpay?connectTimeoutMS=200&serverSelectionTimeoutMS=200");
			builder.UseSetting("Messaging:UseInMemoryTransport", "true");
			builder.UseSetting("Messaging:SkipOutboxPublisher", "true");
		});

	private static void AssertSecurityHeaders(HttpResponseMessage response)
	{
		response.Headers.TryGetValues(ApiHardeningExtensions.ContentTypeOptionsHeader, out var contentTypeOptions)
			.Should().BeTrue();
		contentTypeOptions.Should().Contain(ApiHardeningExtensions.ContentTypeOptionsValue);

		response.Headers.TryGetValues(ApiHardeningExtensions.FrameOptionsHeader, out var frameOptions)
			.Should().BeTrue();
		frameOptions.Should().Contain(ApiHardeningExtensions.FrameOptionsValue);

		response.Headers.TryGetValues(ApiHardeningExtensions.ReferrerPolicyHeader, out var referrerPolicy)
			.Should().BeTrue();
		referrerPolicy.Should().Contain(ApiHardeningExtensions.ReferrerPolicyValue);
	}

	private sealed record HealthPayload(string Status, string Service);
}
