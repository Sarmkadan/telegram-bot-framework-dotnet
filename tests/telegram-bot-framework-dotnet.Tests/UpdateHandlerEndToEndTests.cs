#nullable enable

using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Telegram.Bot.Types;
using Telegram.Bot.Types.Enums;
using TelegramBotFramework.Services;
using Xunit;
using ExecutionContext = TelegramBotFramework.Models.ExecutionContext;

namespace TelegramBotFramework.Tests;

/// <summary>
/// End-to-end tests for <see cref="UpdateHandler"/>: synthetic Telegram <see cref="Update"/> objects are fed
/// through the real handler, with the collaborating services replaced by mocks. No network, no timers.
/// </summary>
public sealed class UpdateHandlerEndToEndTests
{
    private const long TestUserId = 42;
    private const long TestChatId = 4242;

    private readonly Mock<ICommandService> _commandService = new();
    private readonly Mock<ISessionService> _sessionService = new();
    private readonly Mock<IMessageService> _messageService = new();
    private readonly Mock<IUserService> _userService = new();

    private UpdateHandler CreateHandler() =>
        new(
            _commandService.Object,
            _sessionService.Object,
            _messageService.Object,
            _userService.Object,
            NullLogger<UpdateHandler>.Instance);

    [Fact]
    public async Task HandleUpdateAsync_CommandMessage_DispatchesCommandWithUserAndChat()
    {
        // Arrange
        var handler = CreateHandler();
        SetupHappyPathServices();
        _commandService
            .Setup(s => s.GetCommandAsync("start", It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Models.Command { Name = "/start" });
        _commandService
            .Setup(s => s.ExecuteCommandAsync(It.IsAny<ExecutionContext>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((ExecutionContext ctx, CancellationToken _) => ctx);

        // Act
        var result = await handler.HandleUpdateAsync(CreateMessageUpdate(1, "/start arg1"));

        // Assert
        result.UserId.Should().Be(TestUserId);
        result.ChatId.Should().Be(TestChatId);
        result.Command.Should().NotBeNull();
        result.Command!.Name.Should().Be("/start");
        result.Message.Should().NotBeNull();
        result.Message!.Content.Should().Be("/start arg1");
        _commandService.Verify(
            s => s.ExecuteCommandAsync(
                It.Is<ExecutionContext>(c => c.UserId == TestUserId && c.ChatId == TestChatId),
                It.IsAny<CancellationToken>()),
            Times.Once);
        handler.ProcessedCount.Should().Be(1);
        handler.FailedCount.Should().Be(0);
    }

    [Fact]
    public async Task HandleUpdateAsync_PlainTextMessage_DoesNotDispatchAnyCommand()
    {
        // Arrange
        var handler = CreateHandler();
        SetupHappyPathServices();

        // Act
        var result = await handler.HandleUpdateAsync(CreateMessageUpdate(2, "hello there"));

        // Assert
        result.Command.Should().BeNull();
        result.ChatId.Should().Be(TestChatId);
        _commandService.Verify(
            s => s.GetCommandAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()),
            Times.Never);
        _commandService.Verify(
            s => s.ExecuteCommandAsync(It.IsAny<ExecutionContext>(), It.IsAny<CancellationToken>()),
            Times.Never);
        handler.ProcessedCount.Should().Be(1);
    }

    [Fact]
    public async Task HandleUpdateAsync_UnsupportedUpdateType_ReturnsEmptyContextWithoutTouchingServices()
    {
        // Arrange
        var handler = CreateHandler();
        var update = new Update
        {
            Id = 3,
            InlineQuery = new InlineQuery { Id = "iq-1", From = new User { Id = TestUserId, FirstName = "Ann" }, Query = "x", Offset = string.Empty }
        };

        // Act
        var result = await handler.HandleUpdateAsync(update);

        // Assert
        result.Parameters.Should().NotBeNull();
        result.Parameters!["UpdateType"].Should().Be(UpdateType.InlineQuery.ToString());
        result.Parameters["UpdateId"].Should().Be(3);
        VerifyNoServiceCalls();
        handler.ProcessedCount.Should().Be(1);
        handler.FailedCount.Should().Be(0);
    }

    [Fact]
    public async Task HandleUpdateAsync_UpdateWithoutPayload_IsSkippedWithoutThrowing()
    {
        // Arrange
        var handler = CreateHandler();
        var update = new Update { Id = 4 };

        // Act
        var result = await handler.HandleUpdateAsync(update);

        // Assert
        result.Parameters.Should().NotBeNull();
        result.Parameters!["UpdateType"].Should().Be(UpdateType.Unknown.ToString());
        VerifyNoServiceCalls();
        handler.ProcessedCount.Should().Be(1);
        handler.FailedCount.Should().Be(0);
    }

    [Fact]
    public async Task HandleUpdateAsync_CancelledWhileInFlight_ThrowsAndDispatchesNothing()
    {
        // Arrange
        var handler = CreateHandler();
        using var cts = new CancellationTokenSource();
        var lookupStarted = new TaskCompletionSource();
        _userService
            .Setup(s => s.GetOrCreateUserAsync(
                It.IsAny<long>(), It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .Returns(async (long _, string __, string? ___, CancellationToken ct) =>
            {
                lookupStarted.SetResult();
                await Task.Delay(Timeout.Infinite, ct);
                return new Models.BotUser();
            });

        // Act
        var inFlight = handler.HandleUpdateAsync(CreateMessageUpdate(5, "/start"), cts.Token);
        await lookupStarted.Task.WaitAsync(TimeSpan.FromSeconds(10));
        cts.Cancel();

        // Assert
        await FluentActions.Awaiting(() => inFlight).Should().ThrowAsync<OperationCanceledException>();
        handler.ProcessedCount.Should().Be(0);
        _commandService.Verify(
            s => s.ExecuteCommandAsync(It.IsAny<ExecutionContext>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    private void SetupHappyPathServices()
    {
        _userService
            .Setup(s => s.GetOrCreateUserAsync(
                TestUserId, It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Models.BotUser());
        _sessionService
            .Setup(s => s.GetActiveSessionAsync(TestUserId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Models.UserSession { UserId = TestUserId, ChatId = TestChatId });
        _messageService
            .Setup(s => s.ProcessIncomingMessageAsync(It.IsAny<Models.Message>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Models.Message m, CancellationToken _) => m);
    }

    private void VerifyNoServiceCalls()
    {
        _commandService.VerifyNoOtherCalls();
        _sessionService.VerifyNoOtherCalls();
        _messageService.VerifyNoOtherCalls();
        _userService.VerifyNoOtherCalls();
    }

    private static Update CreateMessageUpdate(int updateId, string text) =>
        new()
        {
            Id = updateId,
            Message = new Telegram.Bot.Types.Message
            {
                Id = updateId,
                Text = text,
                Date = DateTime.UtcNow,
                Chat = new Chat { Id = TestChatId, Type = ChatType.Private },
                From = new User { Id = TestUserId, FirstName = "Ann" }
            }
        };
}
