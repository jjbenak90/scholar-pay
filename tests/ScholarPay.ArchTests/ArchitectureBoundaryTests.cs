using System.Reflection;
using FluentAssertions;
using NetArchTest.Rules;
using ScholarPay.Shared;
using Xunit;

namespace ScholarPay.ArchTests;

public sealed class ArchitectureBoundaryTests
{
	private static readonly string[] AllServices =
	[
		ServiceNames.BillingApi,
		ServiceNames.PaymentsWorker,
		ServiceNames.GatewayMock,
		ServiceNames.ReconciliationApi,
	];

	[Fact]
	public void Shared_ShouldNotReferenceAnyServiceAssembly()
	{
		var sharedAssembly = typeof(ServiceNames).Assembly;

		var referencedNames = sharedAssembly
			.GetReferencedAssemblies()
			.Select(a => a.Name)
			.Where(name => name is not null)
			.ToArray();

		referencedNames.Should().NotIntersectWith(AllServices);

		// Exclude ServiceNames because NetArchTest inspects string field constants and matches
		// the service name literals; assembly-level isolation is verified above via GetReferencedAssemblies.
		var result = Types.InAssembly(sharedAssembly)
			.That()
			.DoNotHaveName(nameof(ServiceNames))
			.ShouldNot()
			.HaveDependencyOnAny(AllServices)
			.GetResult();

		result.IsSuccessful.Should().BeTrue(
			$"failing types: {string.Join(", ", result.FailingTypeNames ?? [])}");
	}

	[Theory]
	[InlineData(ServiceNames.BillingApi)]
	[InlineData(ServiceNames.PaymentsWorker)]
	[InlineData(ServiceNames.GatewayMock)]
	[InlineData(ServiceNames.ReconciliationApi)]
	public void Service_ShouldNotDirectlyReferenceOtherServices(string serviceName)
	{
		var assembly = Assembly.Load(serviceName);
		var forbiddenServices = AllServices
			.Where(name => !string.Equals(name, serviceName, StringComparison.Ordinal))
			.ToArray();

		var referencedNames = assembly
			.GetReferencedAssemblies()
			.Select(a => a.Name)
			.Where(name => name is not null)
			.ToArray();

		referencedNames.Should().NotIntersectWith(forbiddenServices);

		var result = Types.InAssembly(assembly)
			.ShouldNot()
			.HaveDependencyOnAny(forbiddenServices)
			.GetResult();

		result.IsSuccessful.Should().BeTrue(
			$"failing types: {string.Join(", ", result.FailingTypeNames ?? [])}");
	}

	[Theory]
	[InlineData(ServiceNames.BillingApi)]
	[InlineData(ServiceNames.PaymentsWorker)]
	[InlineData(ServiceNames.GatewayMock)]
	[InlineData(ServiceNames.ReconciliationApi)]
	public void DomainTypes_ShouldNotDependOnAspNetCore(string serviceName)
	{
		var assembly = Assembly.Load(serviceName);

		var result = Types.InAssembly(assembly)
			.That()
			.ResideInNamespaceMatching(@"\.Domain(\.|$)")
			.ShouldNot()
			.HaveDependencyOn("Microsoft.AspNetCore")
			.GetResult();

		result.IsSuccessful.Should().BeTrue(
			$"failing types: {string.Join(", ", result.FailingTypeNames ?? [])}");
	}
}
