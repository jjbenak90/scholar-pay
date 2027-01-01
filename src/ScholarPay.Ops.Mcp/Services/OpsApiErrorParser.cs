using System.Text.Json;

namespace ScholarPay.Ops.Mcp.Services;

internal static class OpsApiErrorParser
{
	private const int MaxRawErrorChars = 240;

	public static async Task EnsureSuccessAsync(HttpResponseMessage response, CancellationToken cancellationToken)
	{
		if (response.IsSuccessStatusCode)
		{
			return;
		}

		var message = await ReadErrorMessageAsync(response, cancellationToken);
		throw new OpsApiException(
			response.StatusCode,
			$"Upstream API request failed with HTTP {(int)response.StatusCode}: {message}");
	}

	public static async Task<string> ReadErrorMessageAsync(
		HttpResponseMessage response,
		CancellationToken cancellationToken)
	{
		var raw = await response.Content.ReadAsStringAsync(cancellationToken);
		if (string.IsNullOrWhiteSpace(raw))
		{
			return response.ReasonPhrase ?? response.StatusCode.ToString();
		}

		try
		{
			using var doc = JsonDocument.Parse(raw);
			var root = doc.RootElement;
			if (root.ValueKind == JsonValueKind.Object)
			{
				if (TryGetNonEmptyString(root, "detail", out var detail))
				{
					return detail;
				}

				if (TryGetNonEmptyString(root, "error", out var error))
				{
					return error;
				}

				if (TryGetNonEmptyString(root, "title", out var title))
				{
					return title;
				}
			}
		}
		catch (JsonException)
		{
			// Fall back to bounded plain-text snippet when body is not JSON.
		}

		var trimmed = raw.Trim();
		return trimmed.Length <= MaxRawErrorChars
			? trimmed
			: $"{trimmed[..MaxRawErrorChars]}...";
	}

	private static bool TryGetNonEmptyString(JsonElement root, string propertyName, out string value)
	{
		if (root.TryGetProperty(propertyName, out var element)
			&& element.ValueKind == JsonValueKind.String)
		{
			var text = element.GetString();
			if (!string.IsNullOrWhiteSpace(text))
			{
				value = text.Trim();
				return true;
			}
		}

		value = string.Empty;
		return false;
	}
}
