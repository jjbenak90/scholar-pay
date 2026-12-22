using FluentAssertions;
using ScholarPay.Shared;
using Xunit;

namespace ScholarPay.UnitTests;

public sealed class ServiceNamesTests
{
	[Fact]
	public void ServiceNames_AllConstants_AreDistinctAndPrefixedWithScholarPay()
	{
		string[] names =
		[
			ServiceNames.BillingApi,
			ServiceNames.PaymentsWorker,
			ServiceNames.GatewayMock,
			ServiceNames.ReconciliationApi,
		];

		names.Should().OnlyHaveUniqueItems();
		names.Should().AllSatisfy(name => name.Should().StartWith("ScholarPay."));
	}
}
