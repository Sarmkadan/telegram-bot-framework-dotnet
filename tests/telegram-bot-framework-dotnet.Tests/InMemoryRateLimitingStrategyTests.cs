#nullable enable
// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// Tests for InMemoryRateLimitingStrategy class
// =============================================================================

using FluentAssertions;
using Xunit;

namespace TelegramBotFramework.Strategies.Tests;

/// <summary>
/// Tests for the InMemoryRateLimitingStrategy class.
/// </summary>
public sealed class InMemoryRateLimitingStrategyTests : IInMemoryRateLimitingStrategyTests
{
                    /// <summary>
    /// Tests that IsActionAllowedAsync handles boundary conditions correctly.
    /// </summary>
    [Fact]
    public async Task IsActionAllowedAsync_HandlesBoundaryConditionsCorrectly()
    {
        // Arrange
        var strategy = new InMemoryRateLimitingStrategy();
        var key = InMemoryRateLimitingStrategyTestsConstants.AsyncTestKey;
        var limit = InMemoryRateLimitingStrategyTestsConstants.AsyncTestRequestLimit;
        var interval = TimeSpan.FromMilliseconds(200);

        // Fill the rate limit
        for (int i = 0; i < limit; i++)
        {
            (await strategy.IsActionAllowedAsync(key, limit, interval)).Should().BeTrue();
        }

        // Should be blocked
        (await strategy.IsActionAllowedAsync(key, limit, interval)).Should().BeFalse();

        // Wait for requests to expire (the short interval)
        await Task.Delay(interval + TimeSpan.FromMilliseconds(100));

        // After waiting exactly the interval, all previous requests should be expired
        // and new requests should be allowed again
        (await strategy.IsActionAllowedAsync(key, limit, interval)).Should().BeTrue();
    }

    /// <summary>
    /// Tests that different identifiers are limited independently.
    /// </summary>
    [Fact]
    public void IsRequestAllowed_DifferentIdentifiersLimitedIndependently()
    {
        // Arrange
        var strategy = new InMemoryRateLimitingStrategy();
        var identifier1 = InMemoryRateLimitingStrategyTestsConstants.FirstUserIdentifier;
        var identifier2 = InMemoryRateLimitingStrategyTestsConstants.SecondUserIdentifier;

        // Fill identifier1's limit
        for (int i = 0; i < InMemoryRateLimitingStrategyTestsConstants.DefaultRequestLimit; i++)
        {
            strategy.IsRequestAllowed(identifier1).Should().BeTrue();
        }

        // identifier1 should be blocked
        strategy.IsRequestAllowed(identifier1).Should().BeFalse();

        // identifier2 should still be able to make requests
        for (int i = 0; i < InMemoryRateLimitingStrategyTestsConstants.DefaultRequestLimit; i++)
        {
            strategy.IsRequestAllowed(identifier2).Should().BeTrue();
        }
    }
}
