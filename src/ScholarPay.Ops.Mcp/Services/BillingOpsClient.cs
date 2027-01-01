using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using ScholarPay.Ops.Mcp.Domain;
using ScholarPay.Ops.Mcp.Services.Abstractions;

namespace ScholarPay.Ops.Mcp.Services;

public sealed class BillingOpsClient(HttpClient httpClient) : IBillingOpsClient
{
	private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

	public async Task<IReadOnlyList<EnrollmentDto>> GetEnrollmentsAsync(
		CancellationToken cancellationToken = default)
	{
		using var response = await httpClient.GetAsync(new Uri("api/enrollments", UriKind.Relative), cancellationToken);
		await OpsApiErrorParser.EnsureSuccessAsync(response, cancellationToken);
		var items = await response.Content.ReadFromJsonAsync<List<EnrollmentDto>>(JsonOptions, cancellationToken);
		return items ?? [];
	}

	public async Task<IReadOnlyList<PaymentRecordDto>> GetPaymentsAsync(
		string? enrollmentId = null,
		CancellationToken cancellationToken = default)
	{
		var path = string.IsNullOrWhiteSpace(enrollmentId)
			? "api/payments"
			: $"api/payments?enrollmentId={Uri.EscapeDataString(enrollmentId.Trim())}";

		using var response = await httpClient.GetAsync(new Uri(path, UriKind.Relative), cancellationToken);
		await OpsApiErrorParser.EnsureSuccessAsync(response, cancellationToken);
		var items = await response.Content.ReadFromJsonAsync<List<PaymentRecordDto>>(JsonOptions, cancellationToken);
		return items ?? [];
	}

	public async Task<PaymentRecordDto?> GetPaymentByIdAsync(
		string paymentId,
		CancellationToken cancellationToken = default)
	{
		var encodedId = Uri.EscapeDataString(paymentId.Trim());
		using var response = await httpClient.GetAsync(
			new Uri($"api/payments/{encodedId}", UriKind.Relative),
			cancellationToken);

		if (response.StatusCode == HttpStatusCode.NotFound)
		{
			return null;
		}

		await OpsApiErrorParser.EnsureSuccessAsync(response, cancellationToken);
		return await response.Content.ReadFromJsonAsync<PaymentRecordDto>(JsonOptions, cancellationToken);
	}
}
