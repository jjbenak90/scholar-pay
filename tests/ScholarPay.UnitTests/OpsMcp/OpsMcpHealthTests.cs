using FluentAssertions;
using Microsoft.AspNetCore.Mvc;
using ScholarPay.Ops.Mcp.Controllers;
using ScholarPay.Ops.Mcp.Models;
using ScholarPay.Shared;
using Xunit;

namespace ScholarPay.UnitTests.OpsMcp;

[Trait("Category", "OpsMcp")]
public sealed class OpsMcpHealthTests
{
	[Fact]
	public void HealthController_GetHealth_ReturnsHealthyStreamableHttpResponse()
	{
		var controller = new HealthController();

		var result = controller.GetHealth().Result as OkObjectResult;

		result.Should().NotBeNull();
		var payload = result!.Value.Should().BeOfType<OpsMcpHealthResponse>().Subject;
		payload.Status.Should().Be("healthy");
		payload.Service.Should().Be(ServiceNames.OpsMcp);
		payload.Transport.Should().Be("streamable-http");
	}
}
