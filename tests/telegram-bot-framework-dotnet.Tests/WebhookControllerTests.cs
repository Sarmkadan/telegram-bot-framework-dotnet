#nullable enable
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using TelegramBotFramework.Controllers;
using TelegramBotFramework.Integration;
using Xunit;

namespace TelegramBotFramework.Tests;

public sealed class WebhookControllerTests
{
    private const string ConfiguredSecret = "expected-secret";
    private const string ValidUpdateJson = "{\"update_id\":1,\"message\":{\"message_id\":1}}";

    [Fact]
    public async Task ReceiveUpdate_Returns413_ForChunkedBodyLargerThanMaxRequestBodySize()
    {
        // Arrange: no Content-Length header, so only the streamed read can enforce the limit
        var options = new WebhookOptions
        {
            Url = "https://example.com",
            SecretToken = ConfiguredSecret,
            MaxRequestBodySize = 1024
        };
        var controller = CreateController(options);
        var oversizedBody = new string('a', 64 * 1024);
        controller.ControllerContext = CreateContext(oversizedBody, secretToken: ConfiguredSecret);

        // Act
        var result = await controller.ReceiveUpdate(CancellationToken.None);

        // Assert
        result.Should().BeOfType<ObjectResult>()
            .Which.StatusCode.Should().Be(StatusCodes.Status413PayloadTooLarge);
    }

    [Fact]
    public async Task ReceiveUpdate_Returns401_ForInvalidSecretToken()
    {
        // Arrange
        var options = new WebhookOptions { Url = "https://example.com", SecretToken = ConfiguredSecret };
        var controller = CreateController(options);
        controller.ControllerContext = CreateContext(ValidUpdateJson, secretToken: "wrong-secret");

        // Act
        var result = await controller.ReceiveUpdate(CancellationToken.None);

        // Assert
        result.Should().BeOfType<UnauthorizedResult>();
    }

    [Fact]
    public async Task ReceiveUpdate_Returns400_ForMalformedJsonWithValidSecretToken()
    {
        // Arrange
        var options = new WebhookOptions { Url = "https://example.com", SecretToken = ConfiguredSecret };
        var controller = CreateController(options);
        controller.ControllerContext = CreateContext("{\"update_id\":", secretToken: ConfiguredSecret);

        // Act
        var result = await controller.ReceiveUpdate(CancellationToken.None);

        // Assert
        result.Should().BeOfType<BadRequestObjectResult>()
            .Which.StatusCode.Should().Be(StatusCodes.Status400BadRequest);
    }

    private static WebhookController CreateController(WebhookOptions options)
    {
        var apiClientMock = new Mock<ITelegramApiClient>();
        var webhookService = new WebhookService(
            apiClientMock.Object,
            options,
            new Mock<ILogger<WebhookService>>().Object);

        return new WebhookController(webhookService, NullLogger<WebhookController>.Instance);
    }

    private static ControllerContext CreateContext(string body, string secretToken)
    {
        var httpContext = new DefaultHttpContext();
        var bodyBytes = Encoding.UTF8.GetBytes(body);

        httpContext.Request.Body = new MemoryStream(bodyBytes);
        httpContext.Request.Headers[WebhookControllerConstants.SecretTokenHeader] = secretToken;

        return new ControllerContext { HttpContext = httpContext };
    }
}
