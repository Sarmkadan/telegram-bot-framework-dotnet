#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Moq;
using TelegramBotFramework.Events;
using TelegramBotFramework.Integration;
using Xunit;

namespace TelegramBotFramework.Tests;

public sealed class TelegramCircuitBreakerTests
{
    private static readonly TimeSpan OpenDuration = TimeSpan.FromMilliseconds(50);

    [Fact]
    public async Task RecordFailureAsync_BelowThreshold_StaysClosed()
    {
        // Arrange
        var breaker = CreateBreaker(failureThreshold: 3);

        // Act
        await breaker.RecordFailureAsync();
        await breaker.RecordFailureAsync();

        // Assert
        breaker.State.Should().Be(CircuitState.Closed);
        (await breaker.TryAcquireAsync()).Should().BeTrue();
    }

    [Fact]
    public async Task RecordSuccessAsync_AfterPartialFailures_ResetsConsecutiveFailures()
    {
        // Arrange
        var breaker = CreateBreaker(failureThreshold: 3);

        // Act: two failures, a success, then two more failures. Only consecutive failures count.
        await breaker.RecordFailureAsync();
        await breaker.RecordFailureAsync();
        await breaker.RecordSuccessAsync();
        await breaker.RecordFailureAsync();
        await breaker.RecordFailureAsync();

        // Assert
        breaker.State.Should().Be(CircuitState.Closed);

        // Act: the third consecutive failure after the success opens the circuit.
        await breaker.RecordFailureAsync();

        // Assert
        breaker.State.Should().Be(CircuitState.Open);
        (await breaker.TryAcquireAsync()).Should().BeFalse();
    }

    [Fact]
    public async Task RecordFailureAsync_AtThreshold_OpensAndRejectsCalls()
    {
        // Arrange
        var breaker = CreateBreaker(failureThreshold: 3);

        // Act
        await breaker.RecordFailureAsync();
        await breaker.RecordFailureAsync();
        await breaker.RecordFailureAsync();

        // Assert
        breaker.State.Should().Be(CircuitState.Open);
        (await breaker.TryAcquireAsync()).Should().BeFalse();
    }

    [Fact]
    public async Task TryAcquireAsync_OpenDurationElapsed_AdmitsSingleProbe()
    {
        // Arrange
        var breaker = CreateBreaker(failureThreshold: 1);
        await breaker.RecordFailureAsync();
        await Task.Delay(OpenDuration * 2);

        // Act
        var first = await breaker.TryAcquireAsync();
        var concurrent = await Task.WhenAll(
            Enumerable.Range(0, 16).Select(_ => Task.Run(() => breaker.TryAcquireAsync())));

        // Assert
        first.Should().BeTrue();
        breaker.State.Should().Be(CircuitState.HalfOpen);
        concurrent.Should().OnlyContain(admitted => !admitted);
    }

    [Fact]
    public async Task RecordSuccessAsync_ProbeSucceeds_ClosesCircuit()
    {
        // Arrange
        var breaker = CreateBreaker(failureThreshold: 1);
        await breaker.RecordFailureAsync();
        await Task.Delay(OpenDuration * 2);
        (await breaker.TryAcquireAsync()).Should().BeTrue();

        // Act
        await breaker.RecordSuccessAsync();

        // Assert
        breaker.State.Should().Be(CircuitState.Closed);
        (await breaker.TryAcquireAsync()).Should().BeTrue();
    }

    [Fact]
    public async Task RecordFailureAsync_ProbeFails_ReopensWithFreshOpenedAt()
    {
        // Arrange
        var breaker = CreateBreaker(failureThreshold: 1);
        await breaker.RecordFailureAsync();
        await Task.Delay(OpenDuration * 2);
        (await breaker.TryAcquireAsync()).Should().BeTrue();

        // Act
        await breaker.RecordFailureAsync();

        // Assert: the open period restarts from the probe failure, so the circuit still refuses calls
        // even though the original open period has long elapsed.
        breaker.State.Should().Be(CircuitState.Open);
        (await breaker.TryAcquireAsync()).Should().BeFalse();
        breaker.GetPauseDuration().Should().BeGreaterThan(TimeSpan.Zero);
    }

    [Fact]
    public async Task RecordAbandoned_ProbeInFlight_FreesProbeSlot()
    {
        // Arrange
        var breaker = CreateBreaker(failureThreshold: 1);
        await breaker.RecordFailureAsync();
        await Task.Delay(OpenDuration * 2);
        (await breaker.TryAcquireAsync()).Should().BeTrue();
        (await breaker.TryAcquireAsync()).Should().BeFalse();

        // Act
        breaker.RecordAbandoned();

        // Assert: another caller may probe, and the circuit stays half-open.
        (await breaker.TryAcquireAsync()).Should().BeTrue();
        breaker.State.Should().Be(CircuitState.HalfOpen);
    }

    [Fact]
    public async Task RecordFailureAsync_WhileOpen_DoesNotExtendOpenPeriod()
    {
        // Arrange
        var breaker = CreateBreaker(failureThreshold: 1);
        await breaker.RecordFailureAsync();

        // Act: a late failure from a call admitted before the circuit opened, reported mid open period.
        await Task.Delay(OpenDuration / 2);
        await breaker.RecordFailureAsync();
        await Task.Delay(OpenDuration);

        // Assert: the original open period has elapsed, so a probe is admitted.
        (await breaker.TryAcquireAsync()).Should().BeTrue();
        breaker.State.Should().Be(CircuitState.HalfOpen);
    }

    [Fact]
    public async Task GetPauseDuration_Open_ReturnsRemainingOpenTime()
    {
        // Arrange
        var breaker = CreateBreaker(failureThreshold: 1);

        // Act
        await breaker.RecordFailureAsync();
        var pause = breaker.GetPauseDuration();

        // Assert
        pause.Should().BeGreaterThan(TimeSpan.Zero);
        pause.Should().BeLessThanOrEqualTo(OpenDuration);
        breaker.State.Should().Be(CircuitState.Open);

        // Act: once the open period has elapsed, no further wait is required.
        await Task.Delay(OpenDuration * 2);

        // Assert
        breaker.GetPauseDuration().Should().Be(TimeSpan.Zero);
    }

    [Fact]
    public void GetPauseDuration_Closed_ReturnsZero()
    {
        // Arrange
        var breaker = CreateBreaker(failureThreshold: 3);

        // Act
        var pause = breaker.GetPauseDuration();

        // Assert
        pause.Should().Be(TimeSpan.Zero);
    }

    [Fact]
    public async Task GetPauseDuration_ProbeInFlight_ReturnsProbeWaitDuration()
    {
        // Arrange
        var breaker = CreateBreaker(failureThreshold: 1);
        await breaker.RecordFailureAsync();
        await Task.Delay(OpenDuration * 2);
        (await breaker.TryAcquireAsync()).Should().BeTrue();

        // Act
        var pause = breaker.GetPauseDuration();

        // Assert
        pause.Should().Be(TelegramCircuitBreakerConstants.ProbeInFlightWaitDuration);
    }

    [Fact]
    public async Task TryAcquireAndRecord_PublisherThrows_DoesNotPropagate()
    {
        // Arrange
        var publisher = new Mock<IEventPublisher>();
        publisher
            .Setup(p => p.PublishBotStateChangedAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string?>()))
            .ThrowsAsync(new InvalidOperationException("publisher unavailable"));
        var breaker = CreateBreaker(failureThreshold: 1, publisher: publisher.Object);

        // Act
        Func<Task> act = async () =>
        {
            await breaker.RecordFailureAsync();
            await breaker.TryAcquireAsync();
            await Task.Delay(OpenDuration * 2);
            await breaker.TryAcquireAsync();
            await breaker.RecordSuccessAsync();
        };

        // Assert
        await act.Should().NotThrowAsync();
        breaker.State.Should().Be(CircuitState.Closed);
    }

    [Fact]
    public async Task TransitionAsync_EachTransition_PublishesFromAndToStates()
    {
        // Arrange
        var transitions = new List<(string From, string To)>();
        var publisher = new Mock<IEventPublisher>();
        publisher
            .Setup(p => p.PublishBotStateChangedAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string?>()))
            .Callback<string, string, string?>((from, to, _) => transitions.Add((from, to)))
            .Returns(Task.CompletedTask);
        var breaker = CreateBreaker(failureThreshold: 1, publisher: publisher.Object);

        // Act
        await breaker.RecordFailureAsync();                  // Closed -> Open
        await Task.Delay(OpenDuration * 2);
        await breaker.TryAcquireAsync();                     // Open -> HalfOpen
        await breaker.RecordFailureAsync();                  // HalfOpen -> Open
        await Task.Delay(OpenDuration * 2);
        await breaker.TryAcquireAsync();                     // Open -> HalfOpen
        await breaker.RecordSuccessAsync();                  // HalfOpen -> Closed

        // Assert
        transitions.Should().Equal(
            ("Closed", "Open"),
            ("Open", "HalfOpen"),
            ("HalfOpen", "Open"),
            ("Open", "HalfOpen"),
            ("HalfOpen", "Closed"));
    }

    private static TelegramCircuitBreaker CreateBreaker(int failureThreshold, IEventPublisher? publisher = null)
    {
        var options = new CircuitBreakerOptions
        {
            FailureThreshold = failureThreshold,
            OpenDuration = OpenDuration
        };

        return new TelegramCircuitBreaker(
            options,
            publisher,
            new Mock<ILogger<TelegramCircuitBreaker>>().Object);
    }
}
