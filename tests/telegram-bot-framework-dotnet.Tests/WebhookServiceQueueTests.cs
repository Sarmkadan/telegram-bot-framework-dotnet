using System.Collections.Concurrent;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Moq;
using System.Threading;
using System.Threading.Tasks;
using TelegramBotFramework.Integration;
using Xunit;

namespace TelegramBotFramework.Tests;

public sealed class WebhookServiceQueueTests
{
    // Upper bound on awaits that would otherwise hang if a worker never runs. It is a failure guard, not a timing assumption.
    private static readonly TimeSpan GuardTimeout = TimeSpan.FromSeconds(10);

    private readonly Mock<ITelegramApiClient> _apiClientMock;
    private readonly Mock<ILogger<WebhookService>> _loggerMock;

    public WebhookServiceQueueTests()
    {
        _apiClientMock = new Mock<ITelegramApiClient>();
        _loggerMock = new Mock<ILogger<WebhookService>>();
        _apiClientMock.Setup(x => x.SetWebhookAsync(It.IsAny<string>(), It.IsAny<string?>()))
            .ReturnsAsync(ApiResult<bool>.Ok(true));
        _apiClientMock.Setup(x => x.RemoveWebhookAsync()).ReturnsAsync(ApiResult<bool>.Ok(true));
    }

    [Fact]
    public void EnqueueUpdate_ReturnsAccepted_WhileCapacityRemains()
    {
        // Arrange
        var service = CreateService(CreateOptions(capacity: 3));

        // Act
        var results = new[]
        {
            service.EnqueueUpdate(Update(1)),
            service.EnqueueUpdate(Update(2)),
            service.EnqueueUpdate(Update(3))
        };

        // Assert
        results.Should().AllBeEquivalentTo(WebhookEnqueueResult.Accepted);
        service.GetInfo().QueueDepth.Should().Be(3);
    }

    [Fact]
    public async Task EnqueueUpdate_ReturnsRejected_WhenQueueFullWithDefaultPolicy()
    {
        // Arrange
        var handler = new GatedHandler();
        var service = CreateService(CreateOptions(capacity: 2));
        service.OnUpdateReceived += handler.HandleAsync;
        await service.StartAsync(CancellationToken.None);

        // Act
        service.EnqueueUpdate(Update(1)).Should().Be(WebhookEnqueueResult.Accepted);
        await handler.Entered.WaitAsync(GuardTimeout);
        var fillResults = new[] { service.EnqueueUpdate(Update(2)), service.EnqueueUpdate(Update(3)) };
        var overflow = service.EnqueueUpdate(Update(4));

        // Assert
        fillResults.Should().AllBeEquivalentTo(WebhookEnqueueResult.Accepted);
        overflow.Should().Be(WebhookEnqueueResult.Rejected);
        service.GetInfo().QueueDepth.Should().Be(2);
        service.GetInfo().UpdatesDropped.Should().Be(0);

        // Cleanup
        handler.Release();
        await service.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task EnqueueUpdate_DropOldest_EvictsOldestAndIncrementsUpdatesDropped()
    {
        // Arrange
        var handler = new GatedHandler();
        var service = CreateService(CreateOptions(capacity: 2, policy: WebhookQueueFullPolicy.DropOldest));
        service.OnUpdateReceived += handler.HandleAsync;
        await service.StartAsync(CancellationToken.None);
        service.EnqueueUpdate(Update(1));
        await handler.Entered.WaitAsync(GuardTimeout);
        service.EnqueueUpdate(Update(2));
        service.EnqueueUpdate(Update(3));

        // Act
        var result = service.EnqueueUpdate(Update(4));

        // Assert
        result.Should().Be(WebhookEnqueueResult.Accepted);
        service.GetInfo().UpdatesDropped.Should().Be(1);

        handler.Release();
        await service.StopAsync(CancellationToken.None);
        handler.Completed.Should().Equal(1L, 3L, 4L);
    }

    [Fact]
    public async Task EnqueueUpdate_AfterStopAsync_ReturnsClosed()
    {
        // Arrange
        var service = CreateService(CreateOptions());
        await service.StartAsync(CancellationToken.None);
        await service.StopAsync(CancellationToken.None);

        // Act
        var result = service.EnqueueUpdate(Update(1));

        // Assert
        result.Should().Be(WebhookEnqueueResult.Closed);
    }

    [Fact]
    public async Task StopAsync_DrainsQueuedUpdates_WhenHandlerCompletes()
    {
        // Arrange
        var handler = new GatedHandler();
        var service = CreateService(CreateOptions());
        service.OnUpdateReceived += handler.HandleAsync;
        await service.StartAsync(CancellationToken.None);
        service.EnqueueUpdate(Update(1));
        await handler.Entered.WaitAsync(GuardTimeout);
        service.EnqueueUpdate(Update(2));
        service.EnqueueUpdate(Update(3));

        // Act
        var stopTask = service.StopAsync(CancellationToken.None);
        var completedWhileHandlerBlocked = stopTask.IsCompleted;
        handler.Release();
        await stopTask.WaitAsync(GuardTimeout);

        // Assert
        completedWhileHandlerBlocked.Should().BeFalse();
        handler.Completed.Should().Equal(1L, 2L, 3L);
        service.GetInfo().QueueDepth.Should().Be(0);
        _apiClientMock.Verify(x => x.RemoveWebhookAsync(), Times.Once);
    }

    [Fact]
    public async Task StopAsync_WithCancelledToken_AbandonsWorkersWithoutHanging()
    {
        // Arrange
        var handler = new GatedHandler();
        var service = CreateService(CreateOptions());
        service.OnUpdateReceived += handler.HandleAsync;
        await service.StartAsync(CancellationToken.None);
        service.EnqueueUpdate(Update(1));
        await handler.Entered.WaitAsync(GuardTimeout);
        service.EnqueueUpdate(Update(2));
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();

        // Act
        var stopTask = service.StopAsync(cancelled.Token);
        await stopTask.WaitAsync(GuardTimeout);

        // Assert
        stopTask.IsCompletedSuccessfully.Should().BeTrue();
        service.GetInfo().QueueDepth.Should().Be(1);

        handler.Release();
    }

    [Fact]
    public async Task StartAsync_AfterStopAsync_RecreatesQueueAndAcceptsUpdates()
    {
        // Arrange
        var service = CreateService(CreateOptions());
        await service.StartAsync(CancellationToken.None);
        await service.StopAsync(CancellationToken.None);
        var received = new TaskCompletionSource<long>(TaskCreationOptions.RunContinuationsAsynchronously);
        service.OnUpdateReceived += update =>
        {
            received.TrySetResult(update.UpdateId);
            return Task.CompletedTask;
        };

        // Act
        await service.StartAsync(CancellationToken.None);
        var result = service.EnqueueUpdate(Update(7));

        // Assert
        result.Should().Be(WebhookEnqueueResult.Accepted);
        (await received.Task.WaitAsync(GuardTimeout)).Should().Be(7);

        await service.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task Worker_KeepsDispatching_AfterHandlerThrows()
    {
        // Arrange
        var received = new TaskCompletionSource<long>(TaskCreationOptions.RunContinuationsAsynchronously);
        var service = CreateService(CreateOptions());
        service.OnUpdateReceived += update =>
        {
            if (update.UpdateId == 1)
            {
                throw new InvalidOperationException("handler failure");
            }

            received.TrySetResult(update.UpdateId);
            return Task.CompletedTask;
        };
        await service.StartAsync(CancellationToken.None);

        // Act
        service.EnqueueUpdate(Update(1));
        service.EnqueueUpdate(Update(2));

        // Assert
        (await received.Task.WaitAsync(GuardTimeout)).Should().Be(2);

        await service.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task QueueWorkerCount_RunsHandlersConcurrently()
    {
        // Arrange
        const int workerCount = 3;
        var allEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var entered = 0;
        var service = CreateService(CreateOptions(workers: workerCount));
        service.OnUpdateReceived += async update =>
        {
            if (Interlocked.Increment(ref entered) == workerCount)
            {
                allEntered.TrySetResult();
            }

            await release.Task.ConfigureAwait(false);
        };
        await service.StartAsync(CancellationToken.None);

        // Act
        for (var i = 1; i <= workerCount; i++)
        {
            service.EnqueueUpdate(Update(i));
        }

        // Assert: every handler is blocked at once only if the workers run concurrently.
        await allEntered.Task.WaitAsync(GuardTimeout);
        Volatile.Read(ref entered).Should().Be(workerCount);

        release.TrySetResult();
        await service.StopAsync(CancellationToken.None);
    }

    private WebhookService CreateService(WebhookOptions options) =>
        new(_apiClientMock.Object, options, _loggerMock.Object);

    private static WebhookOptions CreateOptions(
        int capacity = WebhookQueueConstants.DefaultQueueCapacity,
        int workers = 1,
        WebhookQueueFullPolicy policy = WebhookQueueFullPolicy.Reject) =>
        new()
        {
            Url = "https://example.com",
            SecretToken = "secret",
            QueueCapacity = capacity,
            QueueWorkerCount = workers,
            QueueFullPolicy = policy
        };

    private static TelegramUpdate Update(long id) => new() { UpdateId = id };

    /// <summary>Handler that blocks until released and records which updates finished.</summary>
    private sealed class GatedHandler
    {
        private readonly TaskCompletionSource _entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _release = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public ConcurrentQueue<long> Completed { get; } = new();

        public Task Entered => _entered.Task;

        public void Release() => _release.TrySetResult();

        public async Task HandleAsync(TelegramUpdate update)
        {
            _entered.TrySetResult();
            await _release.Task.ConfigureAwait(false);
            Completed.Enqueue(update.UpdateId);
        }
    }
}
