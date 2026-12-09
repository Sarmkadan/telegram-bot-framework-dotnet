#nullable enable

using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Telegram.Bot.Types;
using Telegram.Bot.Types.Enums;
using TelegramBotFramework.Commands;
using TelegramBotFramework.Services;
using Xunit;
using ExecutionContext = TelegramBotFramework.Models.ExecutionContext;

namespace TelegramBotFramework.Tests;

/// <summary>
/// End-to-end tests for <see cref="CommandRouter"/>: synthetic Telegram <see cref="Update"/> objects are
/// fed through the same text-extraction and routing path a polling loop would use. No network, no timers.
/// </summary>
public sealed class CommandRouterIntegrationTests
{
    private const long TestUserId = 42;
    private const long TestChatId = 4242;

    private readonly CommandRouter _router = new(NullLogger<CommandRouter>.Instance);

    [Fact]
    public async Task Start_WithoutArguments_RoutesToRegisteredHandler()
    {
        // Arrange
        var handler = new RecordingCommandHandler();
        _router.Register("start", handler);

        // Act
        var result = await DispatchAsync(CreateMessageUpdate(1, "/start"));

        // Assert
        result.Should().NotBeNull();
        handler.Received.Should().ContainSingle();
        handler.Received[0].UserId.Should().Be(TestUserId);
        handler.Received[0].ChatId.Should().Be(TestChatId);
        (handler.Received[0].Parameters ?? new Dictionary<string, object>()).Should().NotContainKey("CommandArgs");
    }

    [Fact]
    public async Task Start_WithArguments_RoutesToSameHandlerAndExposesRawArgs()
    {
        // Arrange
        var handler = new RecordingCommandHandler();
        _router.Register("start", handler);

        // Act
        var plain = await DispatchAsync(CreateMessageUpdate(1, "/start"));
        var withArgs = await DispatchAsync(CreateMessageUpdate(2, "/start arg1 arg2"));

        // Assert
        handler.Received.Should().HaveCount(2);
        plain.Should().NotBeNull();
        withArgs.Should().NotBeNull();
        withArgs!.Parameters.Should().NotBeNull();
        withArgs.Parameters!["CommandArgs"].Should().Be("arg1 arg2");
    }

    [Fact]
    public async Task Route_UnknownCommand_ReturnsNullAndInvokesNoHandler()
    {
        // Arrange
        var handler = new RecordingCommandHandler();
        _router.Register("start", handler);

        // Act
        var result = await DispatchAsync(CreateMessageUpdate(1, "/unknown arg"));

        // Assert
        result.Should().BeNull();
        handler.Received.Should().BeEmpty();
    }

    [Fact]
    public async Task Route_HandlerThrows_NextUpdateIsStillRouted()
    {
        // Arrange
        var startHandler = new RecordingCommandHandler();
        _router.Register("boom", new ThrowingCommandHandler());
        _router.Register("start", startHandler);

        // Act
        var failing = async () => await DispatchAsync(CreateMessageUpdate(1, "/boom"));
        await failing.Should().ThrowAsync<InvalidOperationException>();
        var next = await DispatchAsync(CreateMessageUpdate(2, "/start"));

        // Assert
        next.Should().NotBeNull();
        startHandler.Received.Should().ContainSingle();
    }

    /// <summary>
    /// Feeder stage of the pipeline: extracts the text of a message update and routes it.
    /// Non-message updates and messages without text are not routed.
    /// </summary>
    private async Task<ExecutionContext?> DispatchAsync(Update update)
    {
        var text = update.Message?.Text;
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var context = new ExecutionContext
        {
            UserId = update.Message!.From!.Id,
            ChatId = update.Message.Chat.Id
        };

        return await _router.RouteAsync(text, context).ConfigureAwait(false);
    }

    private static Update CreateMessageUpdate(int updateId, string text)
    {
        return new Update
        {
            Id = updateId,
            Message = new Message
            {
                Id = updateId,
                Text = text,
                Chat = new Chat { Id = TestChatId, Type = ChatType.Private },
                From = new User { Id = TestUserId, FirstName = "Test", IsBot = false }
            }
        };
    }

    private sealed class RecordingCommandHandler : ICommandHandler
    {
        public List<ExecutionContext> Received { get; } = new();

        public Task<ExecutionContext> HandleAsync(ExecutionContext context, CancellationToken cancellationToken = default)
        {
            Received.Add(context);
            return Task.FromResult(context);
        }
    }

    private sealed class ThrowingCommandHandler : ICommandHandler
    {
        public Task<ExecutionContext> HandleAsync(ExecutionContext context, CancellationToken cancellationToken = default)
        {
            throw new InvalidOperationException("handler failure");
        }
    }
}
