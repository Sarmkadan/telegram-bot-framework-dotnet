using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace TelegramBotFramework.Strategies.Tests
{
    /// <summary>
    /// Extension methods that simplify executing the individual test cases of <see cref="InMemoryRateLimitingStrategyTests"/>.
    /// </summary>
    public static class InMemoryRateLimitingStrategyTestsExtensions
    {
        /// <summary>
        /// Executes the asynchronous boundary‑condition test for <c>IsActionAllowedAsync</c>.
        /// </summary>
        /// <param name="tests">The test instance on which to invoke the method.</param>
        /// <returns>
        /// A task that resolves to a tuple containing the test name, a flag indicating success, and any exception that was thrown.
        /// </returns>
        /// <exception cref="ArgumentNullException"><paramref name="tests"/> is <c>null</c>.</exception>
        public static async Task<(string TestName, bool Passed, Exception? Exception)> RunAsyncBoundaryTest(this InMemoryRateLimitingStrategyTests tests)
        {
            ArgumentNullException.ThrowIfNull(tests);

            try
            {
                await tests.IsActionAllowedAsync_HandlesBoundaryConditionsCorrectly().ConfigureAwait(false);
                return (nameof(tests.IsActionAllowedAsync_HandlesBoundaryConditionsCorrectly), true, null);
            }
            catch (Exception ex)
            {
                return (nameof(tests.IsActionAllowedAsync_HandlesBoundaryConditionsCorrectly), false, ex);
            }
        }

        /// <summary>
        /// Executes the test that ensures different identifiers are limited independently.
        /// </summary>
        /// <param name="tests">The test instance on which to invoke the method.</param>
        /// <returns>
        /// A tuple containing the test name, a flag indicating success, and any exception that was thrown.
        /// </returns>
        /// <exception cref="ArgumentNullException"><paramref name="tests"/> is <c>null</c>.</exception>
        public static (string TestName, bool Passed, Exception? Exception) RunIdentifierIsolationTest(this InMemoryRateLimitingStrategyTests tests)
        {
            ArgumentNullException.ThrowIfNull(tests);

            try
            {
                tests.IsRequestAllowed_DifferentIdentifiersLimitedIndependently();
                return (nameof(tests.IsRequestAllowed_DifferentIdentifiersLimitedIndependently), true, null);
            }
            catch (Exception ex)
            {
                return (nameof(tests.IsRequestAllowed_DifferentIdentifiersLimitedIndependently), false, ex);
            }
        }
    }
}
