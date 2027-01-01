using System.Reflection;
using System.Runtime.CompilerServices;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Routing;
using NetArchTest.Rules;
using ScholarPay.Shared;
using ScholarPay.Shared.Contracts;
using Xunit;

namespace ScholarPay.ArchTests;

[Trait("Category", "Architecture")]
public sealed class ArchitectureBoundaryTests
{
	private static readonly string[] AllServices =
	[
		ServiceNames.BillingApi,
		ServiceNames.PaymentsWorker,
		ServiceNames.GatewayMock,
		ServiceNames.ReconciliationApi,
		ServiceNames.OpsMcp,
	];

	private static readonly string[] MonetaryMemberKeywords =
	[
		"Amount",
		"Cents",
		"Fee",
		"Tuition",
		"Drift",
		"Balance",
		"Price",
	];

	private static readonly Type[] ForbiddenFloatingPointTypes =
	[
		typeof(float),
		typeof(float?),
		typeof(double),
		typeof(double?),
	];

	[Theory]
	[InlineData(ServiceNames.BillingApi)]
	[InlineData(ServiceNames.PaymentsWorker)]
	[InlineData(ServiceNames.GatewayMock)]
	[InlineData(ServiceNames.ReconciliationApi)]
	[InlineData(ServiceNames.OpsMcp)]
	[InlineData("MongoDB.Driver")]
	[InlineData("MongoDB.Bson")]
	[InlineData("MassTransit")]
	[InlineData("MassTransit.RabbitMQ")]
	[InlineData("ModelContextProtocol")]
	public void Shared_ShouldNotReferenceServiceOrInfrastructureAssembly(string forbiddenAssemblyPrefix)
	{
		var sharedAssembly = typeof(ServiceNames).Assembly;

		var referencedNames = sharedAssembly
			.GetReferencedAssemblies()
			.Select(a => a.Name)
			.Where(name => name is not null)
			.ToArray();

		referencedNames.Should().NotContain(
			name => name!.Equals(forbiddenAssemblyPrefix, StringComparison.OrdinalIgnoreCase)
				|| name.StartsWith($"{forbiddenAssemblyPrefix}.", StringComparison.OrdinalIgnoreCase),
			$"ScholarPay.Shared must never reference '{forbiddenAssemblyPrefix}'");

		var predicate = Types.InAssembly(sharedAssembly)
			.That()
			.DoNotHaveName(nameof(ServiceNames));

		// ObservabilityExtensions contains the string literal "MassTransit" to subscribe OTel tracing
		// to MassTransit's ActivitySource without referencing the MassTransit assembly (verified above).
		if (string.Equals(forbiddenAssemblyPrefix, "MassTransit", StringComparison.OrdinalIgnoreCase))
		{
			predicate = predicate.And().DoNotHaveName("ObservabilityExtensions");
		}

		var checkedTypes = predicate.GetTypes().ToArray();

		// Anti-vacuity guard: ensure the type filter never silently evaluates zero types.
		checkedTypes.Should().NotBeEmpty();

		var result = predicate
			.ShouldNot()
			.HaveDependencyOn(forbiddenAssemblyPrefix)
			.GetResult();

		result.IsSuccessful.Should().BeTrue(
			$"ScholarPay.Shared must not depend on '{forbiddenAssemblyPrefix}'; failing types: {string.Join(", ", result.FailingTypeNames ?? [])}");
	}

	[Theory]
	[InlineData(ServiceNames.BillingApi)]
	[InlineData(ServiceNames.PaymentsWorker)]
	[InlineData(ServiceNames.GatewayMock)]
	[InlineData(ServiceNames.ReconciliationApi)]
	[InlineData(ServiceNames.OpsMcp)]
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

		var allTypes = Types.InAssembly(assembly).GetTypes().ToArray();
		allTypes.Should().NotBeEmpty($"service assembly '{serviceName}' must contain compiled types");

		var result = Types.InAssembly(assembly)
			.ShouldNot()
			.HaveDependencyOnAny(forbiddenServices)
			.GetResult();

		result.IsSuccessful.Should().BeTrue(
			$"failing types: {string.Join(", ", result.FailingTypeNames ?? [])}");
	}

	[Theory]
	[InlineData(ServiceNames.BillingApi, true)]
	[InlineData(ServiceNames.GatewayMock, true)]
	[InlineData(ServiceNames.PaymentsWorker, false)]
	[InlineData(ServiceNames.ReconciliationApi, true)]
	[InlineData(ServiceNames.OpsMcp, true)]
	public void DomainTypes_ShouldNotDependOnAspNetCore(string serviceName, bool expectDomainTypesPresent)
	{
		var assembly = Assembly.Load(serviceName);

		var domainTypes = Types.InAssembly(assembly)
			.That()
			.ResideInNamespaceMatching(@"\.Domain(\.|$)")
			.GetTypes()
			.ToArray();

		if (expectDomainTypesPresent)
		{
			domainTypes.Should().NotBeEmpty(
				$"anti-vacuity guard: '{serviceName}' must have .Domain types verified by this rule");
		}

		var result = Types.InAssembly(assembly)
			.That()
			.ResideInNamespaceMatching(@"\.Domain(\.|$)")
			.ShouldNot()
			.HaveDependencyOn("Microsoft.AspNetCore")
			.GetResult();

		result.IsSuccessful.Should().BeTrue(
			$"failing types: {string.Join(", ", result.FailingTypeNames ?? [])}");
	}

	[Theory]
	[InlineData(ServiceNames.BillingApi, true)]
	[InlineData(ServiceNames.GatewayMock, true)]
	[InlineData(ServiceNames.ReconciliationApi, true)]
	[InlineData(ServiceNames.OpsMcp, true)]
	[InlineData(ServiceNames.PaymentsWorker, false)]
	public void HttpApiControllers_ShouldFollowWebApiConventionsAndDocumentResponseTypes(
		string serviceName,
		bool expectControllersPresent)
	{
		var assembly = Assembly.Load(serviceName);

		var controllerTypes = assembly
			.GetTypes()
			.Where(t => t.IsClass && !t.IsAbstract && t.Name.EndsWith("Controller", StringComparison.Ordinal))
			.ToArray();

		if (expectControllersPresent)
		{
			controllerTypes.Should().NotBeEmpty(
				$"anti-vacuity guard: HTTP API '{serviceName}' must expose at least one Web API controller");
		}
		else
		{
			controllerTypes.Should().BeEmpty(
				$"background worker '{serviceName}' must not host ASP.NET Core controllers");
			return;
		}

		foreach (var controller in controllerTypes)
		{
			typeof(ControllerBase).IsAssignableFrom(controller)
				.Should().BeTrue($"{controller.FullName} must inherit from ControllerBase");

			controller.GetCustomAttribute<ApiControllerAttribute>()
				.Should().NotBeNull($"{controller.FullName} must be decorated with [ApiController]");

			controller.Namespace.Should().EndWith(
				".Controllers",
				$"{controller.FullName} must reside in a *.Controllers namespace");

			var httpActions = controller
				.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
				.Where(m => m.GetCustomAttributes<HttpMethodAttribute>(inherit: true).Any())
				.ToArray();

			httpActions.Should().NotBeEmpty($"{controller.FullName} must define at least one HTTP action");

			foreach (var action in httpActions)
			{
				action.GetCustomAttributes<ProducesResponseTypeAttribute>(inherit: true)
					.Should().NotBeEmpty(
						$"action {controller.Name}.{action.Name} must declare [ProducesResponseType] for OpenAPI accuracy");
			}
		}
	}

	[Theory]
	[InlineData("ScholarPay.Shared", true)]
	[InlineData(ServiceNames.BillingApi, true)]
	[InlineData(ServiceNames.GatewayMock, true)]
	[InlineData(ServiceNames.PaymentsWorker, false)]
	[InlineData(ServiceNames.ReconciliationApi, true)]
	[InlineData(ServiceNames.OpsMcp, true)]
	public void MonetaryMembers_InDomainModelsAndContracts_MustUseIntegerCentsNeverFloatingPoint(
		string assemblyName,
		bool expectMonetaryMembersPresent)
	{
		var assembly = Assembly.Load(assemblyName);

		var candidateTypes = assembly
			.GetTypes()
			.Where(t => t.Namespace is not null
				&& (t.Namespace.Contains(".Domain", StringComparison.Ordinal)
					|| t.Namespace.Contains(".Contracts", StringComparison.Ordinal)
					|| t.Namespace.Contains(".Chaos", StringComparison.Ordinal)
					|| t.Namespace.Contains(".Models", StringComparison.Ordinal)))
			.ToArray();

		var monetaryProperties = candidateTypes
			.SelectMany(t => t.GetProperties(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly))
			.Where(p => IsMonetaryName(p.Name))
			.ToArray();

		var monetaryFields = candidateTypes
			.SelectMany(t => t.GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly))
			.Where(f => !f.IsDefined(typeof(CompilerGeneratedAttribute), inherit: false) && IsMonetaryName(f.Name))
			.ToArray();

		if (expectMonetaryMembersPresent)
		{
			(monetaryProperties.Length + monetaryFields.Length).Should().BeGreaterThan(
				0,
				$"anti-vacuity guard: '{assemblyName}' must contain monetary members checked by this rule");
		}

		foreach (var prop in monetaryProperties)
		{
			ForbiddenFloatingPointTypes.Should().NotContain(
				prop.PropertyType,
				$"monetary property {prop.DeclaringType?.Name}.{prop.Name} must never use float/double");

			if (prop.Name.EndsWith("Cents", StringComparison.Ordinal))
			{
				(prop.PropertyType == typeof(long) || prop.PropertyType == typeof(long?))
					.Should().BeTrue(
						$"*Cents property {prop.DeclaringType?.Name}.{prop.Name} must be Int64 (long), found {prop.PropertyType.Name}");
			}
		}

		foreach (var field in monetaryFields)
		{
			ForbiddenFloatingPointTypes.Should().NotContain(
				field.FieldType,
				$"monetary field {field.DeclaringType?.Name}.{field.Name} must never use float/double");

			if (field.Name.EndsWith("Cents", StringComparison.Ordinal))
			{
				(field.FieldType == typeof(long) || field.FieldType == typeof(long?))
					.Should().BeTrue(
						$"*Cents field {field.DeclaringType?.Name}.{field.Name} must be Int64 (long), found {field.FieldType.Name}");
			}
		}
	}

	[Theory]
	[InlineData(ServiceNames.BillingApi, true)]
	[InlineData(ServiceNames.GatewayMock, true)]
	[InlineData(ServiceNames.PaymentsWorker, true)]
	[InlineData(ServiceNames.ReconciliationApi, true)]
	[InlineData(ServiceNames.OpsMcp, false)]
	public void PublicAsyncMethods_InControllersAndServices_MustPropagateCancellationTokenAndUseAsyncSuffix(
		string serviceName,
		bool expectAsyncMethodsPresent)
	{
		var assembly = Assembly.Load(serviceName);

		var targetTypes = assembly
			.GetTypes()
			.Where(t => t.IsClass
				&& !t.IsAbstract
				&& t.Namespace is not null
				&& (t.Namespace.EndsWith(".Controllers", StringComparison.Ordinal)
					|| t.Namespace.EndsWith(".Services", StringComparison.Ordinal)))
			.ToArray();

		var asyncMethods = targetTypes
			.SelectMany(t => t.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly))
			.Where(m => !m.IsSpecialName
				&& !string.Equals(m.Name, nameof(IAsyncDisposable.DisposeAsync), StringComparison.Ordinal)
				&& (m.ReturnType == typeof(Task)
					|| (m.ReturnType.IsGenericType && m.ReturnType.GetGenericTypeDefinition() == typeof(Task<>))))
			.ToArray();

		if (expectAsyncMethodsPresent)
		{
			asyncMethods.Should().NotBeEmpty(
				$"anti-vacuity guard: '{serviceName}' must expose async controller/service methods verified by this rule");
		}

		foreach (var method in asyncMethods)
		{
			method.Name.Should().EndWith(
				"Async",
				$"public async method {method.DeclaringType?.Name}.{method.Name} must follow the *Async naming convention");

			method.GetParameters()
				.Should().Contain(
					p => p.ParameterType == typeof(CancellationToken),
					$"public async method {method.DeclaringType?.Name}.{method.Name} must accept a CancellationToken");
		}
	}

	[Theory]
	[InlineData(typeof(PaymentRequested))]
	[InlineData(typeof(PaymentSucceeded))]
	[InlineData(typeof(PaymentFailed))]
	[InlineData(typeof(PaymentReplayRequested))]
	[InlineData(typeof(SettlementReceived))]
	[InlineData(typeof(ReconciliationExceptionRaised))]
	public void DomainEvents_InSharedContracts_MustBeSealedImmutableRecords(Type eventType)
	{
		eventType.Namespace.Should().Be("ScholarPay.Shared.Contracts");
		eventType.IsSealed.Should().BeTrue($"{eventType.Name} must be sealed");

		var mutableSetters = eventType
			.GetProperties(BindingFlags.Public | BindingFlags.Instance)
			.Where(p => p.SetMethod is not null
				&& p.SetMethod.IsPublic
				&& !p.SetMethod.ReturnParameter.GetRequiredCustomModifiers().Contains(typeof(IsExternalInit)))
			.Select(p => p.Name)
			.ToArray();

		mutableSetters.Should().BeEmpty(
			$"domain event {eventType.Name} must be immutable (init-only setters), found mutable setters: {string.Join(", ", mutableSetters)}");
	}

	private static bool IsMonetaryName(string memberName) =>
		MonetaryMemberKeywords.Any(k => memberName.Contains(k, StringComparison.OrdinalIgnoreCase));
}
