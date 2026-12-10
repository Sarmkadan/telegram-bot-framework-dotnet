using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using TelegramBotFramework.Integration;
using Xunit;

namespace TelegramBotFramework.Tests;

public sealed class TelegramApiRetryHandlerTests
{
    private const string RequestUrl = "https://example.test/bot-test/sendMessage";
    private const string RetryAfterOneSecondBody =
        "{\"ok\":false,\"error_code\":429,\"description\":\"Too Many Requests\",\"parameters\":{\"retry_after\":1}}";

    [Fact]
    public async Task ExecuteWithRetryAsync_RateLimitedWithRetryAfterOne_WaitsAtLeastOneSecondBeforeRetry()
    {
        // Arrange
        var stub = new ScriptedHandler(call => call == 1
            ? new HttpResponseMessage(HttpStatusCode.TooManyRequests) { Content = new StringContent(RetryAfterOneSecondBody) }
            : new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{\"ok\":true}") });
        using var httpClient = new HttpClient(stub);
        var handler = CreateRetryHandler(CreateOptions(maxRetryAttempts: 2));

        // Act
        var stopwatch = Stopwatch.StartNew();
        using var response = await handler.ExecuteWithRetryAsync(
            httpClient, RequestUrl, new StringContent("{}"), "sendMessage", isIdempotent: false);
        stopwatch.Stop();

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        stub.CallCount.Should().Be(2);
        stopwatch.Elapsed.Should().BeGreaterThanOrEqualTo(TimeSpan.FromSeconds(1));
    }

    [Fact]
    public async Task ExecuteWithRetryAsync_ServiceUnavailableAlways_RetriesUpToMaxRetryAttempts()
    {
        // Arrange
        const int maxRetryAttempts = 2;
        var stub = new ScriptedHandler(_ => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
        using var httpClient = new HttpClient(stub);
        var handler = CreateRetryHandler(CreateOptions(maxRetryAttempts));

        // Act
        Func<Task> act = () => handler.ExecuteWithRetryAsync(
            httpClient, RequestUrl, null, "getMe", isIdempotent: true);

        // Assert
        await act.Should().ThrowAsync<TelegramServerException>();
        stub.CallCount.Should().Be(maxRetryAttempts + 1);
    }

    [Fact]
    public async Task ExecuteWithRetryAsync_NonIdempotentTimeout_DoesNotRetry()
    {
        // Arrange
        var stub = new ScriptedHandler(_ => throw new TaskCanceledException(
            "Request timed out.", new TimeoutException()));
        using var httpClient = new HttpClient(stub);
        var handler = CreateRetryHandler(CreateOptions(maxRetryAttempts: 2));

        // Act
        Func<Task> act = () => handler.ExecuteWithRetryAsync(
            httpClient, RequestUrl, new StringContent("{}"), "sendMessage", isIdempotent: false);

        // Assert
        await act.Should().ThrowAsync<TaskCanceledException>();
        stub.CallCount.Should().Be(1);
    }

    [Fact]
    public async Task ExecuteWithRetryAsync_IntermediateRetriedResponses_AreDisposed()
    {
        // Arrange
        var contents = new List<TrackingContent>();
        var stub = new ScriptedHandler(call =>
        {
            var (status, body) = call switch
            {
                1 => (HttpStatusCode.TooManyRequests, "{\"ok\":false,\"error_code\":429,\"parameters\":{\"retry_after\":0}}"),
                2 => (HttpStatusCode.ServiceUnavailable, string.Empty),
                _ => (HttpStatusCode.OK, "{\"ok\":true}"),
            };
            var content = new TrackingContent(body);
            contents.Add(content);
            return new HttpResponseMessage(status) { Content = content };
        });
        using var httpClient = new HttpClient(stub);
        var handler = CreateRetryHandler(CreateOptions(maxRetryAttempts: 3));

        // Act
        using var response = await handler.ExecuteWithRetryAsync(
            httpClient, RequestUrl, null, "getMe", isIdempotent: true);

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        contents.Should().HaveCount(3);
        contents[0].IsDisposed.Should().BeTrue();
        contents[1].IsDisposed.Should().BeTrue();
        contents[2].IsDisposed.Should().BeFalse();
    }

    private static TelegramApiRetryOptions CreateOptions(int maxRetryAttempts)
    {
        return new TelegramApiRetryOptions
        {
            MaxRetryAttempts = maxRetryAttempts,
            BaseDelayMilliseconds = 1,
            MaxDelayMilliseconds = 10
        };
    }

    private static TelegramApiRetryHandler CreateRetryHandler(TelegramApiRetryOptions options)
    {
        return new TelegramApiRetryHandler(options, NullLogger<TelegramApiClient>.Instance);
    }

    /// <summary>
    /// Returns a scripted response per 1-based call number and counts calls. Exceptions thrown by the
    /// script are surfaced as faulted tasks, as a real transport would.
    /// </summary>
    private sealed class ScriptedHandler : HttpMessageHandler
    {
        private readonly Func<int, HttpResponseMessage> _script;

        public ScriptedHandler(Func<int, HttpResponseMessage> script)
        {
            _script = script;
        }

        public int CallCount { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            CallCount++;
            try
            {
                return Task.FromResult(_script(CallCount));
            }
            catch (Exception ex)
            {
                return Task.FromException<HttpResponseMessage>(ex);
            }
        }
    }

    private sealed class TrackingContent : StringContent
    {
        public TrackingContent(string content)
            : base(content)
        {
        }

        public bool IsDisposed { get; private set; }

        protected override void Dispose(bool disposing)
        {
            IsDisposed = true;
            base.Dispose(disposing);
        }
    }
}
