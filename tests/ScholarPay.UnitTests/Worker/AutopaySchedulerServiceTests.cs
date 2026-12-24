using System.Collections.Concurrent;
using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Security.Claims;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Microsoft.IdentityModel.Tokens;
using ScholarPay.Payments.Worker.Services;
using ScholarPay.Shared.Security;
using Xunit;

namespace ScholarPay.UnitTests.Worker;

[Trait("Category", "Unit")]
public sealed class AutopaySchedulerServiceTests
{
	private const string TestSigningKey = "AutopayScheduler-Test-SigningKey-32BytesMin-2026!";
	private static readonly Uri BillingBaseAddress = new("http://billing.test/");

	[Theory]
	[InlineData(0)]
	[InlineData(10)]
	[InlineData(300)]
	public async Task ExecuteAsync_WhenDisabled_ExitsImmediatelyWithZeroHttpCalls(int configuredIntervalSeconds)
	{
		var fakeTime = new DeterministicTimeProvider(new DateTimeOffset(2026, 12, 24, 12, 0, 0, TimeSpan.Zero));
		using var clientFactory = new CapturingHttpClientFactory((_, _) =>
			Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)));

		var jwtOptions = MakeJwtOptions();
		using var scheduler = new AutopaySchedulerService(
			clientFactory,
			new JwtTokenService(jwtOptions, fakeTime),
			new AutopaySchedulerOptions { Enabled = false, IntervalSeconds = configuredIntervalSeconds },
			NullLogger<AutopaySchedulerService>.Instance,
			fakeTime);

		await scheduler.StartAsync(CancellationToken.None);
		if (scheduler.ExecuteTask is not null)
		{
			await scheduler.ExecuteTask.WaitAsync(TimeSpan.FromSeconds(2));
		}

		await scheduler.StopAsync(CancellationToken.None);

		fakeTime.TimerCount.Should().Be(0);
		clientFactory.CapturedRequests.Should().BeEmpty();
	}

	[Theory]
	// Sub-minimum intervals clamp to MinIntervalSeconds (10s)
	[InlineData(-5, 10)]
	[InlineData(0, 10)]
	[InlineData(1, 10)]
	[InlineData(9, 10)]
	// At or above minimum honors configured interval
	[InlineData(10, 10)]
	[InlineData(30, 30)]
	[InlineData(300, 300)]
	public async Task ExecuteAsync_WhenEnabled_ClampsIntervalAndSendsVerifiedAdminJwtOnEachTick(
		int configuredIntervalSeconds,
		int expectedEffectiveSeconds)
	{
		// Anchor fakeTime back by expectedEffectiveSeconds so advancing lands on current UTC when JWT validates.
		var fakeTime = new DeterministicTimeProvider(DateTimeOffset.UtcNow.AddSeconds(-expectedEffectiveSeconds));
		var firstCallCompleted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

		using var clientFactory = new CapturingHttpClientFactory((_, _) =>
		{
			firstCallCompleted.TrySetResult();
			return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
		});

		var jwtOptions = MakeJwtOptions();
		using var scheduler = new AutopaySchedulerService(
			clientFactory,
			new JwtTokenService(jwtOptions, fakeTime),
			new AutopaySchedulerOptions { Enabled = true, IntervalSeconds = configuredIntervalSeconds },
			NullLogger<AutopaySchedulerService>.Instance,
			fakeTime);

		await scheduler.StartAsync(CancellationToken.None);
		await fakeTime.WaitForTimerRegistrationAsync(1);

		// One second before effective interval: must NOT have fired yet.
		fakeTime.Advance(TimeSpan.FromSeconds(expectedEffectiveSeconds - 1));
		await Task.Yield();
		clientFactory.CapturedRequests.Should().BeEmpty();

		// Crossing exact interval boundary triggers POST api/autopay/run.
		fakeTime.Advance(TimeSpan.FromSeconds(1));
		await firstCallCompleted.Task.WaitAsync(TimeSpan.FromSeconds(2));

		await scheduler.StopAsync(CancellationToken.None);

		clientFactory.CapturedRequests.Should().ContainSingle();
		var captured = clientFactory.CapturedRequests.Single();
		captured.Method.Should().Be(HttpMethod.Post);
		captured.RequestUri.Should().Be(new Uri(BillingBaseAddress, "api/autopay/run"));
		captured.AuthorizationScheme.Should().Be("Bearer");
		captured.AuthorizationParameter.Should().NotBeNullOrWhiteSpace();

		var handler = new JwtSecurityTokenHandler();
		var principal = handler.ValidateToken(
			captured.AuthorizationParameter!,
			JwtTokenService.CreateTokenValidationParameters(jwtOptions),
			out var validatedToken);

		var jwt = validatedToken.Should().BeOfType<JwtSecurityToken>().Subject;
		jwt.Header.Alg.Should().Be(SecurityAlgorithms.HmacSha256);
		principal.IsInRole(Roles.Admin).Should().BeTrue();
		principal.FindFirstValue(ClaimTypes.NameIdentifier).Should().Be("svc-autopay-worker");
	}

	public static TheoryData<string, Func<HttpResponseMessage>> TransientFailureCases() =>
		new()
		{
			{ "http-500-internal-error", () => new HttpResponseMessage(HttpStatusCode.InternalServerError) },
			{ "http-503-unavailable", () => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) },
			{ "network-http-request-exception", () => throw new HttpRequestException("Billing API unreachable") },
			{ "transient-task-canceled-timeout", () => throw new TaskCanceledException("HTTP client timeout") },
		};

	[Theory]
	[MemberData(nameof(TransientFailureCases))]
	public async Task ExecuteAsync_TransientFailuresOnFirstTick_SurvivesLoopAndRunsNextTick(
		string scenarioName,
		Func<HttpResponseMessage> firstTickBehavior)
	{
		var fakeTime = new DeterministicTimeProvider(DateTimeOffset.UtcNow);
		var attempt = 0;
		var firstAttemptCompleted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		var secondAttemptCompleted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

		using var clientFactory = new CapturingHttpClientFactory((_, _) =>
		{
			var current = Interlocked.Increment(ref attempt);
			if (current == 1)
			{
				firstAttemptCompleted.TrySetResult();
				return Task.FromResult(firstTickBehavior());
			}

			secondAttemptCompleted.TrySetResult();
			return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
		});

		var jwtOptions = MakeJwtOptions();
		using var scheduler = new AutopaySchedulerService(
			clientFactory,
			new JwtTokenService(jwtOptions, fakeTime),
			new AutopaySchedulerOptions { Enabled = true, IntervalSeconds = AutopaySchedulerOptions.MinIntervalSeconds },
			NullLogger<AutopaySchedulerService>.Instance,
			fakeTime);

		await scheduler.StartAsync(CancellationToken.None);

		// Wait deterministically until loop enters its first Task.Delay, then advance Tick 1.
		await fakeTime.WaitForTimerRegistrationAsync(1);
		fakeTime.Advance(TimeSpan.FromSeconds(AutopaySchedulerOptions.MinIntervalSeconds));
		await firstAttemptCompleted.Task.WaitAsync(TimeSpan.FromSeconds(2));

		// Wait deterministically until loop survives the failure and enters its second Task.Delay.
		await fakeTime.WaitForTimerRegistrationAsync(2);
		fakeTime.Advance(TimeSpan.FromSeconds(AutopaySchedulerOptions.MinIntervalSeconds));
		await secondAttemptCompleted.Task.WaitAsync(TimeSpan.FromSeconds(2));

		await scheduler.StopAsync(CancellationToken.None);

		attempt.Should().Be(2, $"scheduler must survive '{scenarioName}' and continue polling");
	}

	private static JwtOptions MakeJwtOptions() =>
		new()
		{
			Issuer = "ScholarPay.Test.Auth",
			Audience = "ScholarPay.Test.Clients",
			SigningKey = TestSigningKey,
			TokenLifetimeMinutes = 60,
		};

	private sealed record CapturedRequest(
		HttpMethod Method,
		Uri? RequestUri,
		string? AuthorizationScheme,
		string? AuthorizationParameter);

	private sealed class DeterministicTimeProvider(DateTimeOffset startUtc) : FakeTimeProvider(startUtc)
	{
		private readonly ConcurrentDictionary<int, TaskCompletionSource> _waiters = new();
		private int _timerCount;

		public int TimerCount => Volatile.Read(ref _timerCount);

		public Task WaitForTimerRegistrationAsync(int expectedCount)
		{
			if (Volatile.Read(ref _timerCount) >= expectedCount)
			{
				return Task.CompletedTask;
			}

			var tcs = _waiters.GetOrAdd(
				expectedCount,
				_ => new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));

			if (Volatile.Read(ref _timerCount) >= expectedCount)
			{
				tcs.TrySetResult();
			}

			return tcs.Task.WaitAsync(TimeSpan.FromSeconds(2));
		}

		public override ITimer CreateTimer(
			TimerCallback callback,
			object? state,
			TimeSpan dueTime,
			TimeSpan period)
		{
			var timer = base.CreateTimer(callback, state, dueTime, period);
			var newCount = Interlocked.Increment(ref _timerCount);
			foreach (var pair in _waiters)
			{
				if (pair.Key <= newCount)
				{
					pair.Value.TrySetResult();
				}
			}

			return timer;
		}
	}

	private sealed class CapturingHttpClientFactory : IHttpClientFactory, IDisposable
	{
		private readonly DelegateHandler _handler;
		private readonly HttpClient _client;

		public ConcurrentQueue<CapturedRequest> CapturedRequests { get; } = new();

		public CapturingHttpClientFactory(
			Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> responder)
		{
			_handler = new DelegateHandler(CapturedRequests, responder);
			_client = new HttpClient(_handler) { BaseAddress = BillingBaseAddress };
		}

		public HttpClient CreateClient(string name)
		{
			name.Should().Be(AutopaySchedulerService.BillingClientName);
			return _client;
		}

		public void Dispose()
		{
			_client.Dispose();
			_handler.Dispose();
		}

		private sealed class DelegateHandler(
			ConcurrentQueue<CapturedRequest> captured,
			Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> responder) : HttpMessageHandler
		{
			protected override Task<HttpResponseMessage> SendAsync(
				HttpRequestMessage request,
				CancellationToken cancellationToken)
			{
				captured.Enqueue(new CapturedRequest(
					request.Method,
					request.RequestUri,
					request.Headers.Authorization?.Scheme,
					request.Headers.Authorization?.Parameter));
				return responder(request, cancellationToken);
			}
		}
	}
}
