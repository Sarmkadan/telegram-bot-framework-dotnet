#nullable enable
// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// Interface for InMemoryRateLimitingStrategyTests
// =============================================================================

using System.Threading.Tasks;

namespace TelegramBotFramework.Strategies.Tests;

/// <summary>
/// Interface for tests of the InMemoryRateLimitingStrategy class.
/// </summary>
public interface IInMemoryRateLimitingStrategyTests
{
    Task IsActionAllowedAsync_HandlesBoundaryConditionsCorrectly();
    void IsRequestAllowed_DifferentIdentifiersLimitedIndependently();
    Task IsActionAllowedAsync_ConfiguredLimitOfTwo_BlocksThirdCall();
    Task IsActionAllowedAsync_SeparateInstances_DoNotShareState();
    Task IsActionAllowedAsync_ExpiredIdentifier_IsEvictedOnNextSweep();
}