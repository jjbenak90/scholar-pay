using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Xunit;

namespace ScholarPay.IntegrationTests;

[Trait("Category", "Contract")]
[Trait("Category", "Integration")]
public sealed class BillingOpenApiAndCorsTests(WebApplicationFactory<Program> factory)
	: IClassFixture<WebApplicationFactory<Program>>
{
	[Fact]
	public async Task OpenApiV1_Document_MatchesCommittedGoldenRoutesAndIntegerCentSchemas()
	{
		using var configuredFactory = CreateFactory();
		using var client = configuredFactory.CreateClient();

		var response = await client.GetAsync(new Uri("/openapi/v1.json", UriKind.Relative));

		response.StatusCode.Should().Be(HttpStatusCode.OK);
		var rawJson = await response.Content.ReadAsStringAsync();

		using var doc = JsonDocument.Parse(rawJson);
		var root = doc.RootElement;
		root.GetProperty("openapi").GetString().Should().StartWith("3.");

		var actualSurface = ExtractNormalizedApiSurface(root.GetProperty("paths"));
		var goldenPath = Path.Combine(AppContext.BaseDirectory, "Golden", "openapi-billing.golden.json");
		File.Exists(goldenPath).Should().BeTrue($"committed OpenAPI golden must exist at '{goldenPath}'");

		var expectedSurface = JsonNode.Parse(await File.ReadAllTextAsync(goldenPath));
		JsonNode.DeepEquals(actualSurface, expectedSurface).Should().BeTrue(
			$"Billing OpenAPI route/status surface drifted from committed golden snapshot.\nActual:\n{actualSurface.ToJsonString(new JsonSerializerOptions { WriteIndented = true })}");

		// Verify every monetary *Cents schema property across OpenAPI components uses integer (int64), never number/float.
		var monetaryPropertiesChecked = 0;
		var schemas = root.GetProperty("components").GetProperty("schemas");
		foreach (var schema in schemas.EnumerateObject())
		{
			if (!schema.Value.TryGetProperty("properties", out var properties))
			{
				continue;
			}

			foreach (var prop in properties.EnumerateObject())
			{
				if (!prop.Name.EndsWith("Cents", StringComparison.Ordinal))
				{
					continue;
				}

				monetaryPropertiesChecked++;
				AssertIntegerCentSchema(schema.Name, prop.Name, prop.Value);
			}
		}

		monetaryPropertiesChecked.Should().BeGreaterThanOrEqualTo(5, "anti-vacuity: OpenAPI must document integer *Cents fields");
	}

	[Theory]
	// Happy paths: default configured origin across HTTP verbs
	[InlineData(null, "http://localhost:4200", "POST", "/api/payments", true)]
	[InlineData(null, "http://localhost:4200", "GET", "/api/enrollments", true)]
	[InlineData(null, "http://localhost:4200", "PATCH", "/api/enrollments/ENR-001/autopay", true)]
	// Happy path: custom configured origin
	[InlineData("https://portal.lincoln.edu", "https://portal.lincoln.edu", "POST", "/api/payments", true)]
	// Non-happy paths: untrusted origins, wrong port, subdomain spoof, mismatched custom origin
	[InlineData(null, "https://evil.example", "POST", "/api/payments", false)]
	[InlineData(null, "http://localhost:4201", "GET", "/api/enrollments", false)]
	[InlineData(null, "http://localhost:4200.evil.example", "POST", "/api/payments", false)]
	[InlineData("https://portal.lincoln.edu", "http://localhost:4200", "POST", "/api/payments", false)]
	public async Task CorsPreflight_AllowedAndUntrustedOrigins_ReturnsExpectedCorsHeaders(
		string? configuredOrigin,
		string requestOrigin,
		string requestedMethod,
		string targetPath,
		bool expectAllowed)
	{
		using var configuredFactory = CreateFactory(configuredOrigin);
		using var client = configuredFactory.CreateClient();

		using var preflight = new HttpRequestMessage(HttpMethod.Options, new Uri(targetPath, UriKind.Relative));
		preflight.Headers.Add("Origin", requestOrigin);
		preflight.Headers.Add("Access-Control-Request-Method", requestedMethod);
		preflight.Headers.Add("Access-Control-Request-Headers", "authorization,content-type,idempotency-key");

		var response = await client.SendAsync(preflight);

		var hasAllowOrigin = response.Headers.TryGetValues("Access-Control-Allow-Origin", out var allowedOrigins);
		var hasAllowCredentials = response.Headers.TryGetValues("Access-Control-Allow-Credentials", out var allowCredentials);

		if (expectAllowed)
		{
			hasAllowOrigin.Should().BeTrue($"origin '{requestOrigin}' should be permitted by CORS");
			allowedOrigins.Should().Contain(requestOrigin);
			hasAllowCredentials.Should().BeTrue();
			allowCredentials.Should().Contain("true");
		}
		else
		{
			hasAllowOrigin.Should().BeFalse($"untrusted origin '{requestOrigin}' must NOT be permitted by CORS");
		}
	}

	private WebApplicationFactory<Program> CreateFactory(string? frontendOrigin = null) =>
		factory.WithWebHostBuilder(builder =>
		{
			builder.UseSetting("Mongo:SkipStartupInitialization", "true");
			builder.UseSetting("Mongo:ConnectionString", "mongodb://127.0.0.1:1");
			builder.UseSetting("Messaging:UseInMemoryTransport", "true");
			builder.UseSetting("Messaging:SkipOutboxPublisher", "true");
			if (!string.IsNullOrWhiteSpace(frontendOrigin))
			{
				builder.UseSetting("Frontend:Origin", frontendOrigin);
			}
		});

	private static JsonObject ExtractNormalizedApiSurface(JsonElement pathsElement)
	{
		var normalized = new JsonObject();

		foreach (var pathEntry in pathsElement.EnumerateObject().OrderBy(p => p.Name, StringComparer.Ordinal))
		{
			var methodsObj = new JsonObject();
			foreach (var methodEntry in pathEntry.Value.EnumerateObject().OrderBy(m => m.Name, StringComparer.Ordinal))
			{
				if (!methodEntry.Value.TryGetProperty("responses", out var responsesElement))
				{
					continue;
				}

				var statusArray = new JsonArray();
				foreach (var code in responsesElement.EnumerateObject()
					.Select(r => r.Name)
					.OrderBy(c => c, StringComparer.Ordinal))
				{
					statusArray.Add(code);
				}

				methodsObj[methodEntry.Name] = statusArray;
			}

			normalized[pathEntry.Name] = methodsObj;
		}

		return normalized;
	}

	private static void AssertIntegerCentSchema(string schemaName, string propertyName, JsonElement propSchema)
	{
		propSchema.TryGetProperty("format", out var formatElement).Should().BeTrue(
			$"schema '{schemaName}.{propertyName}' must specify format 'int64'");
		formatElement.GetString().Should().Be("int64");

		propSchema.TryGetProperty("type", out var typeElement).Should().BeTrue();
		if (typeElement.ValueKind == JsonValueKind.String)
		{
			typeElement.GetString().Should().Be("integer");
		}
		else if (typeElement.ValueKind == JsonValueKind.Array)
		{
			var types = typeElement.EnumerateArray().Select(e => e.GetString()).ToArray();
			types.Should().Contain("integer");
			types.Should().NotContain("number");
		}
	}
}
