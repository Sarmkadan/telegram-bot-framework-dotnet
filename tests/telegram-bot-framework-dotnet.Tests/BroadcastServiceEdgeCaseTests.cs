#nullable enable

using Moq;
using TelegramBotFramework.Integration;
using TelegramBotFramework.Services;
using Xunit;

namespace TelegramBotFramework.Tests;

public class BroadcastServiceEdgeCaseTests
{
    private readonly Mock<ITelegramApiClient> _mockApiClient = new();

    [Fact]
    public async Task BroadcastAsync_WithEmptyChatList_ReturnsSuccessWithZeroSent()
    {
        var service = new BroadcastService(_mockApiClient.Object);

        var result = await service.BroadcastAsync(Array.Empty<long>(), "message");

        Assert.Equal(0, result.TotalChats);
        Assert.Equal(0, result.ProcessedCount);
        Assert.Equal(0, result.SuccessCount);
        Assert.Equal(0, result.FailedCount);
        Assert.True(result.AllSuccessful);
        _mockApiClient.Verify(
            client => client.SendMessageAsync(It.IsAny<long>(), It.IsAny<string>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task BroadcastAsync_WithNullOrWhitespaceMessage_ThrowsArgumentException(string? message)
    {
        var service = new BroadcastService(_mockApiClient.Object);

        var exception = await Assert.ThrowsAsync<ArgumentException>(() =>
            service.BroadcastAsync(new[] { 1L }, message!));

        Assert.Equal("messageText", exception.ParamName);
        _mockApiClient.Verify(
            client => client.SendMessageAsync(It.IsAny<long>(), It.IsAny<string>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task BroadcastAsync_WhenCancelledMidBroadcast_StopsSendingAndReturnsPartialResult()
    {
        var service = new BroadcastService(_mockApiClient.Object);
        using var cancellationSource = new CancellationTokenSource();
        _mockApiClient
            .Setup(client => client.SendMessageAsync(It.IsAny<long>(), "message", It.IsAny<CancellationToken>()))
            .ReturnsAsync(ApiResult<bool>.Ok(true));

        Task CancelAfterFirstChat(BroadcastProgress progress)
        {
            cancellationSource.Cancel();
            return Task.CompletedTask;
        }

        var result = await service.BroadcastAsync(
            new[] { 1L, 2L, 3L },
            "message",
            OneChatPerBatchOptions(),
            CancelAfterFirstChat,
            cancellationSource.Token);

        Assert.Equal(3, result.TotalChats);
        Assert.Equal(1, result.ProcessedCount);
        Assert.Equal(1, result.SuccessCount);
        Assert.Contains("cancelled", result.Summary!, StringComparison.OrdinalIgnoreCase);
        _mockApiClient.Verify(
            client => client.SendMessageAsync(It.IsAny<long>(), "message", It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact]
    public async Task BroadcastAsync_WhenApiCallsFail_CollectsFailuresAndContinuesSending()
    {
        var service = new BroadcastService(_mockApiClient.Object);
        _mockApiClient.Setup(client => client.SendMessageAsync(1L, "message", It.IsAny<CancellationToken>()))
            .ReturnsAsync(ApiResult<bool>.Fail(null, "Telegram rejected the request"));
        _mockApiClient.Setup(client => client.SendMessageAsync(2L, "message", It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("API unavailable"));
        _mockApiClient.Setup(client => client.SendMessageAsync(3L, "message", It.IsAny<CancellationToken>()))
            .ReturnsAsync(ApiResult<bool>.Ok(true));

        var result = await service.BroadcastAsync(
            new[] { 1L, 2L, 3L },
            "message",
            new BroadcastOptions { ContinueOnError = true, MessagesPerSecond = 0 });

        Assert.Equal(3, result.ProcessedCount);
        Assert.Equal(1, result.SuccessCount);
        Assert.Equal(2, result.FailedCount);
        Assert.Contains(result.Failures, failure => failure.ChatId == 1L);
        Assert.Contains(result.Failures, failure =>
            failure.ChatId == 2L && failure.ErrorMessage == "API unavailable");
        _mockApiClient.Verify(
            client => client.SendMessageAsync(It.IsAny<long>(), "message", It.IsAny<CancellationToken>()),
            Times.Exactly(3));
    }

    [Fact]
    public async Task BroadcastAsync_WithProgressCallback_ReportsMonotonicallyIncreasingProcessedCounts()
    {
        var service = new BroadcastService(_mockApiClient.Object);
        var processedCounts = new List<int>();
        _mockApiClient
            .Setup(client => client.SendMessageAsync(It.IsAny<long>(), "message", It.IsAny<CancellationToken>()))
            .ReturnsAsync(ApiResult<bool>.Ok(true));

        Task RecordProgress(BroadcastProgress progress)
        {
            processedCounts.Add(progress.ProcessedCount);
            return Task.CompletedTask;
        }

        await service.BroadcastAsync(
            new[] { 1L, 2L, 3L, 4L },
            "message",
            OneChatPerBatchOptions(),
            RecordProgress);

        Assert.Equal(new[] { 1, 2, 3, 4 }, processedCounts);
        Assert.All(
            processedCounts.Zip(processedCounts.Skip(1)),
            pair => Assert.True(pair.First < pair.Second));
    }

    [Fact]
    public async Task BroadcastAsync_WhenCancelledWhileWaitingForRateLimiter_SecondBroadcastSucceeds()
    {
        // Arrange
        var service = new BroadcastService(_mockApiClient.Object);
        var options = new BroadcastOptions { MessagesPerSecond = 3, BatchDelay = TimeSpan.Zero };
        var firstSendEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFirstSend = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var sendCalls = 0;
        _mockApiClient
            .Setup(client => client.SendMessageAsync(It.IsAny<long>(), "message", It.IsAny<CancellationToken>()))
            .Returns<long, string, CancellationToken>(async (_, _, _) =>
            {
                // Only the first send holds the rate limiter; keep it in flight past cancellation
                // so the other chats are cancelled while waiting on the limiter.
                if (Interlocked.Increment(ref sendCalls) == 1)
                {
                    firstSendEntered.TrySetResult();
                    await releaseFirstSend.Task.ConfigureAwait(false);
                }

                return ApiResult<bool>.Ok(true);
            });
        using var cancellationSource = new CancellationTokenSource();

        // Act
        var cancelledBroadcast = service.BroadcastAsync(
            new[] { 1L, 2L, 3L },
            "message",
            options,
            null,
            cancellationSource.Token);
        await firstSendEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        cancellationSource.Cancel();
        releaseFirstSend.SetResult();
        var cancelledResult = await cancelledBroadcast;
        var secondResult = await service.BroadcastAsync(new[] { 4L, 5L, 6L }, "message", options);

        // Assert
        Assert.DoesNotContain("Broadcast failed", cancelledResult.Summary!, StringComparison.Ordinal);
        Assert.True(secondResult.AllSuccessful);
        Assert.Equal(3, secondResult.SuccessCount);
    }

    [Fact]
    public async Task BroadcastAsync_WithMaxConcurrencyFour_KeepsFourSendsInFlight()
    {
        // Arrange
        var service = new BroadcastService(_mockApiClient.Object);
        var options = new BroadcastOptions { MessagesPerSecond = 0, MaxConcurrency = 4 };
        var gate = new object();
        var inFlight = 0;
        var peakInFlight = 0;
        var fourInFlight = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _mockApiClient
            .Setup(client => client.SendMessageAsync(It.IsAny<long>(), "message", It.IsAny<CancellationToken>()))
            .Returns<long, string, CancellationToken>(async (_, _, _) =>
            {
                lock (gate)
                {
                    inFlight++;
                    peakInFlight = Math.Max(peakInFlight, inFlight);
                    if (inFlight == 4)
                    {
                        fourInFlight.TrySetResult();
                    }
                }

                // Block until all four sends are in flight. The timeout keeps a serial regression from hanging.
                await fourInFlight.Task.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);

                lock (gate)
                {
                    inFlight--;
                }

                return ApiResult<bool>.Ok(true);
            });

        // Act
        var result = await service.BroadcastAsync(new[] { 1L, 2L, 3L, 4L }, "message", options);

        // Assert
        Assert.Equal(4, result.SuccessCount);
        Assert.Equal(4, peakInFlight);
    }

    private static BroadcastOptions OneChatPerBatchOptions() => new()
    {
        MessagesPerSecond = 1,
        BatchDelay = TimeSpan.Zero
    };
}
