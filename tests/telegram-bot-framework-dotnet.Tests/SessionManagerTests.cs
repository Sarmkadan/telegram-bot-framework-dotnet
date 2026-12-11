#nullable enable
// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =============================================================================

using FluentAssertions;
using Microsoft.Extensions.Logging;
using Moq;
using TelegramBotFramework.Repositories;
using TelegramBotFramework.Services;
using Xunit;

namespace TelegramBotFramework.Tests;

/// <summary>
/// Unit tests for <see cref="SessionManager"/>, exercised over a real <see cref="SessionService"/>
/// backed by <see cref="InMemorySessionRepository"/>.
/// </summary>
public sealed class SessionManagerTests : IDisposable
{
    private const long FirstUserId = 1001;
    private const long SecondUserId = 1002;
    private const long ChatId = 2001;
    private const int ParallelAcquireCount = 50;
    private const int ExpireThresholdMs = 300;
    private const int AgeBeyondThresholdMs = 600;

    private readonly InMemorySessionRepository _repository = new();
    private readonly SessionManager _manager;

    /// <summary>
    /// Initializes a new instance of the <see cref="SessionManagerTests"/> class with a default inactivity threshold.
    /// </summary>
    public SessionManagerTests()
    {
        _manager = CreateManager(TimeSpan.FromMinutes(30));
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _manager.Dispose();
    }

    private SessionManager CreateManager(TimeSpan inactivityThreshold)
    {
        var sessionService = new SessionService(_repository, new Mock<ILogger<SessionService>>().Object);
        return new SessionManager(sessionService, new Mock<ILogger<SessionManager>>().Object, inactivityThreshold);
    }

    /// <summary>
    /// Tests that acquiring twice for the same user returns the same active session and counts it once.
    /// </summary>
    [Fact]
    public async Task AcquireSessionAsync_CalledTwiceForSameUser_ReturnsSameSession()
    {
        // Arrange
        var first = await _manager.AcquireSessionAsync(FirstUserId, ChatId);

        // Act
        var second = await _manager.AcquireSessionAsync(FirstUserId, ChatId);

        // Assert
        second.SessionId.Should().Be(first.SessionId);
        _manager.ActiveSessionCount.Should().Be(1);
    }

    /// <summary>
    /// Tests that different users receive distinct sessions.
    /// </summary>
    [Fact]
    public async Task AcquireSessionAsync_DifferentUsers_ReturnsDistinctSessions()
    {
        // Arrange & Act
        var first = await _manager.AcquireSessionAsync(FirstUserId, ChatId);
        var second = await _manager.AcquireSessionAsync(SecondUserId, ChatId);

        // Assert
        second.SessionId.Should().NotBe(first.SessionId);
        second.UserId.Should().Be(SecondUserId);
        _manager.ActiveSessionCount.Should().Be(2);
    }

    /// <summary>
    /// Tests that releasing an unknown session identifier does nothing.
    /// </summary>
    [Fact]
    public async Task ReleaseSessionAsync_UnknownSessionId_IsNoOp()
    {
        // Arrange
        await _manager.AcquireSessionAsync(FirstUserId, ChatId);

        // Act
        var act = () => _manager.ReleaseSessionAsync("unknown-session");

        // Assert
        await act.Should().NotThrowAsync();
        _manager.ActiveSessionCount.Should().Be(1);
    }

    /// <summary>
    /// Tests that releasing an already-released session does not disturb the user's newer active session.
    /// </summary>
    [Fact]
    public async Task ReleaseSessionAsync_AlreadyReleasedSession_IsNoOp()
    {
        // Arrange
        var released = await _manager.AcquireSessionAsync(FirstUserId, ChatId);
        await _manager.ReleaseSessionAsync(released.SessionId);
        var current = await _manager.AcquireSessionAsync(FirstUserId, ChatId);

        // Act
        var act = () => _manager.ReleaseSessionAsync(released.SessionId);

        // Assert
        await act.Should().NotThrowAsync();
        _manager.ActiveSessionCount.Should().Be(1);
        var reacquired = await _manager.AcquireSessionAsync(FirstUserId, ChatId);
        reacquired.SessionId.Should().Be(current.SessionId);
    }

    /// <summary>
    /// Tests that releasing an active session decrements the active session count.
    /// </summary>
    [Fact]
    public async Task ReleaseSessionAsync_ActiveSession_DecrementsActiveSessionCount()
    {
        // Arrange
        var first = await _manager.AcquireSessionAsync(FirstUserId, ChatId);
        await _manager.AcquireSessionAsync(SecondUserId, ChatId);

        // Act
        await _manager.ReleaseSessionAsync(first.SessionId);

        // Assert
        _manager.ActiveSessionCount.Should().Be(1);
    }

    /// <summary>
    /// Tests that expiration removes only sessions idle past the threshold and returns how many were removed.
    /// </summary>
    [Fact]
    public async Task ExpireInactiveSessionsAsync_OnlyIdleSessionsPastThreshold_RemovesThemAndReturnsCount()
    {
        // Arrange
        using var manager = CreateManager(TimeSpan.FromMilliseconds(ExpireThresholdMs));
        var idle = await manager.AcquireSessionAsync(FirstUserId, ChatId);
        await Task.Delay(AgeBeyondThresholdMs);
        var fresh = await manager.AcquireSessionAsync(SecondUserId, ChatId);

        // Act
        var expired = await manager.ExpireInactiveSessionsAsync();

        // Assert
        expired.Should().Be(1);
        manager.ActiveSessionCount.Should().Be(1);
        (await manager.AcquireSessionAsync(SecondUserId, ChatId)).SessionId.Should().Be(fresh.SessionId);
        (await manager.AcquireSessionAsync(FirstUserId, ChatId)).SessionId.Should().NotBe(idle.SessionId);
    }

    /// <summary>
    /// Tests that expiration reports zero when no session is past the threshold.
    /// </summary>
    [Fact]
    public async Task ExpireInactiveSessionsAsync_NoSessionsPastThreshold_ReturnsZero()
    {
        // Arrange
        await _manager.AcquireSessionAsync(FirstUserId, ChatId);

        // Act
        var expired = await _manager.ExpireInactiveSessionsAsync();

        // Assert
        expired.Should().Be(0);
        _manager.ActiveSessionCount.Should().Be(1);
    }

    /// <summary>
    /// Tests that concurrent acquisitions for one user yield exactly one session.
    /// </summary>
    [Fact]
    public async Task AcquireSessionAsync_ParallelCallsForSameUser_YieldsExactlyOneSession()
    {
        // Arrange
        var tasks = Enumerable.Range(0, ParallelAcquireCount)
            .Select(_ => Task.Run(() => _manager.AcquireSessionAsync(FirstUserId, ChatId)))
            .ToArray();

        // Act
        var sessions = await Task.WhenAll(tasks);

        // Assert
        sessions.Select(s => s.SessionId).Distinct().Should().HaveCount(1);
        _manager.ActiveSessionCount.Should().Be(1);
        (await _repository.GetByUserIdAsync(FirstUserId)).Count(s => s.IsActive).Should().Be(1);
    }

    /// <summary>
    /// Tests that an already-cancelled token makes acquisition throw and creates no session.
    /// </summary>
    [Fact]
    public async Task AcquireSessionAsync_CancelledToken_ThrowsAndCreatesNoSession()
    {
        // Arrange
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        // Act
        var act = () => _manager.AcquireSessionAsync(FirstUserId, ChatId, cts.Token);

        // Assert
        await act.Should().ThrowAsync<OperationCanceledException>();
        _manager.ActiveSessionCount.Should().Be(0);
        (await _repository.GetByUserIdAsync(FirstUserId)).Should().BeEmpty();
    }

    /// <summary>
    /// Tests that an already-cancelled token makes release throw and leaves the session active.
    /// </summary>
    [Fact]
    public async Task ReleaseSessionAsync_CancelledToken_ThrowsAndKeepsSessionActive()
    {
        // Arrange
        var session = await _manager.AcquireSessionAsync(FirstUserId, ChatId);
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        // Act
        var act = () => _manager.ReleaseSessionAsync(session.SessionId, cts.Token);

        // Assert
        await act.Should().ThrowAsync<OperationCanceledException>();
        _manager.ActiveSessionCount.Should().Be(1);
    }

    /// <summary>
    /// Tests that an already-cancelled token makes expiration throw.
    /// </summary>
    [Fact]
    public async Task ExpireInactiveSessionsAsync_CancelledToken_Throws()
    {
        // Arrange
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        // Act
        var act = () => _manager.ExpireInactiveSessionsAsync(cts.Token);

        // Assert
        await act.Should().ThrowAsync<OperationCanceledException>();
    }

    /// <summary>
    /// Tests that every operation throws <see cref="ObjectDisposedException"/> after disposal.
    /// </summary>
    [Fact]
    public async Task Methods_AfterDispose_ThrowObjectDisposedException()
    {
        // Arrange
        var session = await _manager.AcquireSessionAsync(FirstUserId, ChatId);
        _manager.Dispose();

        // Act & Assert
        await FluentActions.Awaiting(() => _manager.AcquireSessionAsync(FirstUserId, ChatId))
            .Should().ThrowAsync<ObjectDisposedException>();
        await FluentActions.Awaiting(() => _manager.ReleaseSessionAsync(session.SessionId))
            .Should().ThrowAsync<ObjectDisposedException>();
        await FluentActions.Awaiting(() => _manager.ExpireInactiveSessionsAsync())
            .Should().ThrowAsync<ObjectDisposedException>();
    }

    /// <summary>
    /// Tests that disposing clears the active session count and that a second dispose is harmless.
    /// </summary>
    [Fact]
    public async Task Dispose_ClearsActiveSessionCount_AndIsIdempotent()
    {
        // Arrange
        await _manager.AcquireSessionAsync(FirstUserId, ChatId);

        // Act
        _manager.Dispose();
        var act = () => _manager.Dispose();

        // Assert
        act.Should().NotThrow();
        _manager.ActiveSessionCount.Should().Be(0);
    }
}
