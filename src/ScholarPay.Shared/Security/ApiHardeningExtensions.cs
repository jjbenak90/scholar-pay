using System.Diagnostics;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.DependencyInjection;

namespace ScholarPay.Shared.Security;

public static class ApiHardeningExtensions
{
	public const long MaxRequestBodySizeBytes = 1_048_576;
	public const string ContentTypeOptionsHeader = "X-Content-Type-Options";
	public const string ContentTypeOptionsValue = "nosniff";
	public const string FrameOptionsHeader = "X-Frame-Options";
	public const string FrameOptionsValue = "DENY";
	public const string ReferrerPolicyHeader = "Referrer-Policy";
	public const string ReferrerPolicyValue = "no-referrer";

	public static IServiceCollection AddScholarPayApiHardening(this IServiceCollection services)
	{
		ArgumentNullException.ThrowIfNull(services);

		services.AddProblemDetails(options =>
		{
			options.CustomizeProblemDetails = context =>
			{
				var traceId = Activity.Current?.TraceId.ToString() ?? context.HttpContext.TraceIdentifier;
				context.ProblemDetails.Extensions["traceId"] = traceId;
			};
		});

		services.Configure<KestrelServerOptions>(options =>
		{
			options.Limits.MaxRequestBodySize = MaxRequestBodySizeBytes;
		});

		return services;
	}

	public static WebApplication UseScholarPayApiHardening(this WebApplication app)
	{
		ArgumentNullException.ThrowIfNull(app);

		app.Use(static async (context, next) =>
		{
			context.Response.OnStarting(static state =>
			{
				var httpContext = (HttpContext)state;
				var headers = httpContext.Response.Headers;
				headers.TryAdd(ContentTypeOptionsHeader, ContentTypeOptionsValue);
				headers.TryAdd(FrameOptionsHeader, FrameOptionsValue);
				headers.TryAdd(ReferrerPolicyHeader, ReferrerPolicyValue);
				return Task.CompletedTask;
			}, context);

			if (context.Request.ContentLength is > MaxRequestBodySizeBytes)
			{
				await WritePayloadTooLargeAsync(context);
				return;
			}

			await next();
		});

		app.UseExceptionHandler();

		return app;
	}

	private static async Task WritePayloadTooLargeAsync(HttpContext context)
	{
		var traceId = Activity.Current?.TraceId.ToString() ?? context.TraceIdentifier;
		var problem = new ProblemDetails
		{
			Status = StatusCodes.Status413PayloadTooLarge,
			Title = "Payload Too Large",
			Detail = $"Request body exceeds the maximum allowed size of {MaxRequestBodySizeBytes} bytes.",
			Instance = context.Request.Path,
		};
		problem.Extensions["traceId"] = traceId;

		context.Response.StatusCode = StatusCodes.Status413PayloadTooLarge;
		await context.Response.WriteAsJsonAsync(
			problem,
			options: null,
			contentType: "application/problem+json",
			cancellationToken: context.RequestAborted);
	}
}
