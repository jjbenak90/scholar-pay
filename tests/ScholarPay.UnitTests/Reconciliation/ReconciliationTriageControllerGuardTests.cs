using System.Net;
using System.Security.Claims;
using System.Text;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using ScholarPay.Reconciliation.Api.Controllers;
using ScholarPay.Reconciliation.Api.Models;
using ScholarPay.Shared.Chaos;
using Xunit;

namespace ScholarPay.UnitTests.Reconciliation;

public sealed class ReconciliationTriageControllerGuardTests
{
	[Theory]
	[InlineData(-1)]
	[InlineData(-60)]
	[InlineData(int.MinValue)]
	public async Task ReconciliationController_RunSweepAsync_NegativeGracePeriod_Returns400ProblemDetails(
		int negativeSeconds)
	{
		var controller = new ReconciliationController(engineService: null!);
		controller.ControllerContext = new ControllerContext
		{
			HttpContext = new DefaultHttpContext
			{
				User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, "adm-001")], "Test")),
			},
		};

		var result = await controller.RunSweepAsync(new ReconciliationSweepRequest(negativeSeconds));

		var objectResult = result.Result.Should().BeOfType<ObjectResult>().Subject;
		objectResult.StatusCode.Should().Be(StatusCodes.Status400BadRequest);
		var problem = objectResult.Value.Should().BeOfType<ProblemDetails>().Subject;
		problem.Detail.Should().Contain("zero or greater");
	}

	[Theory]
	[InlineData("get-200-ok", "GET", HttpStatusCode.OK, """{"gatewayFailureRatePercent":25,"gatewayLatencyMs":150,"injectDuplicateWebhook":true,"dropSettlementWebhook":false,"amountDriftCents":-100,"updatedBy":"adm-001"}""", false, StatusCodes.Status200OK)]
	[InlineData("get-empty-null-502", "GET", HttpStatusCode.OK, "null", false, StatusCodes.Status502BadGateway)]
	[InlineData("get-network-error-502", "GET", HttpStatusCode.OK, "", true, StatusCodes.Status502BadGateway)]
	[InlineData("put-400-passthrough", "PUT", HttpStatusCode.BadRequest, "Failure rate out of range", false, StatusCodes.Status400BadRequest)]
	[InlineData("put-503-maps-502", "PUT", HttpStatusCode.ServiceUnavailable, "Down", false, StatusCodes.Status502BadGateway)]
	[InlineData("put-null-body-502", "PUT", HttpStatusCode.OK, "null", false, StatusCodes.Status502BadGateway)]
	[InlineData("put-network-error-502", "PUT", HttpStatusCode.OK, "", true, StatusCodes.Status502BadGateway)]
	[InlineData("reset-500-maps-502", "POST", HttpStatusCode.InternalServerError, "Err", false, StatusCodes.Status502BadGateway)]
	[InlineData("reset-null-body-502", "POST", HttpStatusCode.OK, "null", false, StatusCodes.Status502BadGateway)]
	[InlineData("reset-network-error-502", "POST", HttpStatusCode.OK, "", true, StatusCodes.Status502BadGateway)]
	public async Task AdminChaosController_UpstreamResponseMatrix_MapsExpectedHttpStatus(
		string scenario,
		string method,
		HttpStatusCode upstreamStatus,
		string upstreamBody,
		bool throwNetworkError,
		int expectedStatusCode)
	{
		using var handler = new StubHttpMessageHandler(upstreamStatus, upstreamBody, throwNetworkError);
		var factory = new SingleClientHttpClientFactory(handler);
		var controller = new AdminChaosController(factory, engineService: null!);
		controller.ControllerContext = new ControllerContext
		{
			HttpContext = new DefaultHttpContext
			{
				User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, "adm-unit")], "Test")),
			},
		};

		ActionResult<ChaosSettings> actionResult = method switch
		{
			"GET" => await controller.GetChaosSettingsAsync(),
			"PUT" => await controller.UpdateChaosSettingsAsync(new ChaosSettings { GatewayFailureRatePercent = 10 }),
			"POST" => await controller.ResetChaosSettingsAsync(),
			_ => throw new InvalidOperationException($"Unsupported method: {method}"),
		};

		if (expectedStatusCode == StatusCodes.Status200OK)
		{
			var ok = actionResult.Result.Should().BeOfType<OkObjectResult>(scenario).Subject;
			var settings = ok.Value.Should().BeOfType<ChaosSettings>().Subject;
			settings.GatewayFailureRatePercent.Should().Be(25);
			settings.InjectDuplicateWebhook.Should().BeTrue();
			settings.AmountDriftCents.Should().Be(-100);
		}
		else
		{
			var problemResult = actionResult.Result.Should().BeOfType<ObjectResult>(scenario).Subject;
			problemResult.StatusCode.Should().Be(expectedStatusCode, scenario);
			problemResult.Value.Should().BeOfType<ProblemDetails>(scenario);
		}
	}

	[Fact]
	public void TriageRequestAndProxyOptionDefaults_ExposeExpectedValues()
	{
		var sweep = new ReconciliationSweepRequest();
		sweep.GracePeriodSeconds.Should().BeNull();

		var triage = new TriageActionRequest("OPS_CODE", "Notes");
		triage.ReasonCode.Should().Be("OPS_CODE");
		triage.Notes.Should().Be("Notes");

		var proxyOptions = new GatewayChaosProxyOptions();
		proxyOptions.BaseUrl.Should().Be(GatewayChaosProxyOptions.DefaultBaseUrl);
	}

	private sealed class SingleClientHttpClientFactory(HttpMessageHandler handler) : IHttpClientFactory
	{
		public HttpClient CreateClient(string name) =>
			new(handler, disposeHandler: false)
			{
				BaseAddress = new Uri("http://gateway.unit.local/"),
			};
	}

	private sealed class StubHttpMessageHandler(
		HttpStatusCode statusCode,
		string responseBody,
		bool throwNetworkError) : HttpMessageHandler
	{
		protected override Task<HttpResponseMessage> SendAsync(
			HttpRequestMessage request,
			CancellationToken cancellationToken)
		{
			if (throwNetworkError)
			{
				throw new HttpRequestException("Simulated upstream failure");
			}

			var response = new HttpResponseMessage(statusCode)
			{
				Content = new StringContent(responseBody, Encoding.UTF8, "application/json"),
			};
			return Task.FromResult(response);
		}
	}
}
