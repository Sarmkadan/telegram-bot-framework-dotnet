#nullable enable
// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// ====================================================================

namespace TelegramBotFramework.Integration;

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using TelegramBotFramework.Utilities;

/// <summary>
/// Client for interacting with Telegram Bot API.
/// Provides methods for sending messages, managing updates, and querying bot state.
/// </summary>
/// <remarks>
/// The client validates request arguments before sending them (invalid arguments throw) and reports rejected
/// requests and transport failures through <see cref="ApiResult{T}"/> instead of throwing.
/// </remarks>
public sealed class TelegramApiClient : ITelegramApiClient
{
    private readonly HttpClientFactory _httpClientFactory;
    private readonly string _botToken;
    private readonly ILogger<TelegramApiClient> _logger;
    private readonly TelegramApiRetryHandler _retryHandler;
    private readonly TelegramApiRetryOptions _retryOptions;
    private readonly TelegramCircuitBreaker? _circuitBreaker;

    /// <summary>
    /// Initializes a new instance of the <see cref="TelegramApiClient"/> class.
    /// </summary>
    /// <param name="botToken">The bot token obtained from BotFather.</param>
    /// <param name="httpClientFactory">Optional factory used to create the underlying HTTP client.</param>
    /// <param name="logger">Optional logger used to record client activity.</param>
    /// <param name="retryOptions">Optional retry configuration; defaults are used when not provided.</param>
    /// <param name="circuitBreaker">Optional circuit breaker that stops calls to Telegram while the API is degraded.</param>
    /// <exception cref="ArgumentException">Thrown when <paramref name="botToken"/> is empty or has an invalid format, or when <paramref name="retryOptions"/> contains invalid values.</exception>
    public TelegramApiClient(
        string botToken,
        HttpClientFactory? httpClientFactory = null,
        ILogger<TelegramApiClient>? logger = null,
        TelegramApiRetryOptions? retryOptions = null,
        TelegramCircuitBreaker? circuitBreaker = null)
    {
        if (string.IsNullOrWhiteSpace(botToken))
            throw new ArgumentException("Bot token cannot be empty", nameof(botToken));

        if (!ValidationUtility.IsValidTelegramToken(botToken))
            throw new ArgumentException("Invalid Telegram bot token format", nameof(botToken));

        _botToken = botToken;
        _httpClientFactory = httpClientFactory ?? new HttpClientFactory();
        _logger = logger ?? new ConsoleLogger<TelegramApiClient>();

        _retryOptions = retryOptions ?? new TelegramApiRetryOptions();
        _retryOptions.Validate();
        _retryHandler = new TelegramApiRetryHandler(_retryOptions, _logger);
        _circuitBreaker = circuitBreaker;
    }

    /// <summary>
    /// Gets the circuit breaker guarding this client's Telegram API calls, or <see langword="null"/> when none was supplied.
    /// </summary>
    public TelegramCircuitBreaker? CircuitBreaker => _circuitBreaker;

    /// <summary>
    /// Sends a simple text message to a chat.
    /// </summary>
    /// <param name="chatId">Unique identifier for the target chat or username of the target channel (in the format @channelusername)</param>
    /// <param name="text">Text of the message to be sent</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests</param>
    /// <returns>A result whose value is <see langword="true"/> when the message was sent; otherwise a failed result.</returns>
    /// <exception cref="ArgumentException">Thrown when <paramref name="chatId"/> is invalid or <paramref name="text"/> is empty or exceeds the maximum message length.</exception>
    /// <exception cref="OperationCanceledException">Thrown when <paramref name="cancellationToken"/> is canceled before the request is sent.</exception>
    public async Task<ApiResult<bool>> SendMessageAsync(long chatId, string text, CancellationToken cancellationToken = default)
    {
        if (!ValidationUtility.IsValidTelegramChatId(chatId))
            throw new ArgumentException("Invalid chat ID", nameof(chatId));

        if (string.IsNullOrWhiteSpace(text))
            throw new ArgumentException("Message text cannot be empty", nameof(text));

        if (text.Length > TelegramApiClientConstants.MaxMessageTextLength)
            throw new ArgumentException("Message text cannot exceed 4096 characters", nameof(text));

        cancellationToken.ThrowIfCancellationRequested();

        var payload = new { chat_id = chatId, text = text };
        return await SendApiRequestAsync(TelegramApiClientConstants.SendMessageMethod, payload, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Sends a message with inline keyboard buttons.
    /// </summary>
    /// <param name="chatId">Unique identifier for the target chat or username of the target channel (in the format @channelusername)</param>
    /// <param name="text">Text of the message to be sent</param>
    /// <param name="buttonLabels">Two-dimensional array representing the keyboard layout where each inner array is a row of buttons</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests</param>
    /// <returns>A result whose value is <see langword="true"/> when the message was sent; otherwise a failed result.</returns>
    /// <exception cref="ArgumentException">Thrown when <paramref name="chatId"/>, <paramref name="text"/>, or a button label is invalid.</exception>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="buttonLabels"/> is <see langword="null"/>.</exception>
    /// <exception cref="OperationCanceledException">Thrown when <paramref name="cancellationToken"/> is canceled before the request is sent.</exception>
    public async Task<ApiResult<bool>> SendMessageWithButtonsAsync(long chatId, string text, string[][] buttonLabels, CancellationToken cancellationToken = default)
    {
        if (!ValidationUtility.IsValidTelegramChatId(chatId))
            throw new ArgumentException("Invalid chat ID", nameof(chatId));

        if (string.IsNullOrWhiteSpace(text))
            throw new ArgumentException("Message text cannot be empty", nameof(text));

        if (text.Length > TelegramApiClientConstants.MaxMessageTextLength)
            throw new ArgumentException("Message text cannot exceed 4096 characters", nameof(text));

        if (buttonLabels == null)
            throw new ArgumentNullException(nameof(buttonLabels));

        if (buttonLabels.Any(row => row == null))
            throw new ArgumentException("Button label rows cannot be null", nameof(buttonLabels));

        if (buttonLabels.Any(row => row.Any(string.IsNullOrWhiteSpace)))
            throw new ArgumentException("Button labels cannot be empty", nameof(buttonLabels));

        cancellationToken.ThrowIfCancellationRequested();

        var buttons = buttonLabels.Select(row =>
            row.Select(label => new { text = label, callback_data = label }).ToArray()
        ).ToArray();

        var payload = new
        {
            chat_id = chatId,
            text = text,
            reply_markup = new { inline_keyboard = buttons }
        };

        return await SendApiRequestAsync(TelegramApiClientConstants.SendMessageMethod, payload, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Edits a previously sent message.
    /// </summary>
    /// <param name="chatId">Unique identifier for the target chat or username of the target channel (in the format @channelusername)</param>
    /// <param name="messageId">Identifier of the sent message</param>
    /// <param name="newText">New text of the message</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests</param>
    /// <returns>A result whose value is <see langword="true"/> when the message was edited; otherwise a failed result.</returns>
    /// <exception cref="ArgumentException">Thrown when <paramref name="chatId"/> is invalid, <paramref name="messageId"/> is not positive, or <paramref name="newText"/> is invalid.</exception>
    /// <exception cref="OperationCanceledException">Thrown when <paramref name="cancellationToken"/> is canceled before the request is sent.</exception>
    public async Task<ApiResult<bool>> EditMessageAsync(long chatId, int messageId, string newText, CancellationToken cancellationToken = default)
    {
        if (!ValidationUtility.IsValidTelegramChatId(chatId))
            throw new ArgumentException("Invalid chat ID", nameof(chatId));

        if (messageId <= 0)
            throw new ArgumentException("Message ID must be positive", nameof(messageId));

        if (string.IsNullOrWhiteSpace(newText))
            throw new ArgumentException("Message text cannot be empty", nameof(newText));

        if (newText.Length > TelegramApiClientConstants.MaxMessageTextLength)
            throw new ArgumentException("Message text cannot exceed 4096 characters", nameof(newText));

        cancellationToken.ThrowIfCancellationRequested();

        var payload = new { chat_id = chatId, message_id = messageId, text = newText };
        return await SendApiRequestAsync(TelegramApiClientConstants.EditMessageTextMethod, payload, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Deletes a message from a chat.
    /// </summary>
    /// <param name="chatId">Unique identifier for the target chat or username of the target channel (in the format @channelusername)</param>
    /// <param name="messageId">Identifier of the message to delete</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests</param>
    /// <returns>A result whose value is <see langword="true"/> when the message was deleted; otherwise a failed result.</returns>
    /// <exception cref="ArgumentException">Thrown when <paramref name="chatId"/> is invalid or <paramref name="messageId"/> is not positive.</exception>
    /// <exception cref="OperationCanceledException">Thrown when <paramref name="cancellationToken"/> is canceled before the request is sent.</exception>
    public async Task<ApiResult<bool>> DeleteMessageAsync(long chatId, int messageId, CancellationToken cancellationToken = default)
    {
        if (!ValidationUtility.IsValidTelegramChatId(chatId))
            throw new ArgumentException("Invalid chat ID", nameof(chatId));

        if (messageId <= 0)
            throw new ArgumentException("Message ID must be positive", nameof(messageId));

        cancellationToken.ThrowIfCancellationRequested();

        var payload = new { chat_id = chatId, message_id = messageId };
        return await SendApiRequestAsync(TelegramApiClientConstants.DeleteMessageMethod, payload, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Sends a poll to a chat.
    /// </summary>
    /// <param name="chatId">Target chat identifier</param>
    /// <param name="question">Poll question (1-256 characters)</param>
    /// <param name="options">List of answer options (2-10 options, each 1-100 characters)</param>
    /// <param name="allowsMultipleAnswers">Whether users can select multiple answers</param>
    /// <param name="cancellationToken">Cancellation token</param>
    /// <returns>A result carrying the message ID of the sent poll if successful; otherwise a failed result.</returns>
    /// <exception cref="ArgumentException">Thrown when the chat identifier, question, or answer options are invalid.</exception>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="options"/> is <see langword="null"/>.</exception>
    /// <exception cref="OperationCanceledException">Thrown when <paramref name="cancellationToken"/> is canceled before the request is sent.</exception>
    public async Task<ApiResult<int>> SendPollAsync(long chatId, string question, string[] options, bool allowsMultipleAnswers = false, CancellationToken cancellationToken = default)
    {
        if (!ValidationUtility.IsValidTelegramChatId(chatId))
            throw new ArgumentException("Invalid chat ID", nameof(chatId));

        if (string.IsNullOrWhiteSpace(question) || question.Length > TelegramApiClientConstants.MaxPollQuestionLength)
            throw new ArgumentException("Question must be 1-256 characters", nameof(question));

        if (options == null)
            throw new ArgumentNullException(nameof(options));

        if (options.Length < TelegramApiClientConstants.MinPollOptions
            || options.Length > TelegramApiClientConstants.MaxPollOptions)
            throw new ArgumentException("Must provide 2-10 options", nameof(options));

        if (options.Any(o => string.IsNullOrWhiteSpace(o) || o.Length > TelegramApiClientConstants.MaxPollOptionLength))
            throw new ArgumentException("Each option must be 1-100 characters", nameof(options));

        cancellationToken.ThrowIfCancellationRequested();

        var payload = new
        {
            chat_id = chatId,
            question = question,
            options = options,
            allows_multiple_answers = allowsMultipleAnswers
        };

        if (!await TryAcquireCircuitAsync(TelegramApiClientConstants.SendPollMethod).ConfigureAwait(false))
        {
            return ApiResult<int>.Fail(null, TelegramApiClientConstants.CircuitOpenDescription);
        }

        try
        {
            var client = _httpClientFactory.GetTelegramClient();
            var url = string.Format(
                CultureInfo.InvariantCulture,
                TelegramApiClientConstants.BotApiUrlFormat,
                _botToken,
                TelegramApiClientConstants.SendPollMethod);

            var json = JsonUtility.Serialize(payload);
            var content = new StringContent(json, Encoding.UTF8, TelegramApiClientConstants.JsonContentType);

            var response = await client.PostAsync(url, content, cancellationToken).ConfigureAwait(false);
            await ReportResponseOutcomeAsync(response.StatusCode).ConfigureAwait(false);

            if (response.IsSuccessStatusCode)
            {
                var responseContent = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                using var doc = JsonDocument.Parse(responseContent);
                var root = doc.RootElement;

                if (root.TryGetProperty("ok", out var okElement) && okElement.GetBoolean() &&
                    root.TryGetProperty("result", out var resultElement) &&
                    resultElement.TryGetProperty("message_id", out var messageIdElement))
                {
                    return ApiResult<int>.Ok(messageIdElement.GetInt32());
                }
            }

            var errorContent = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            _logger.LogWarning("Poll send failed: Status: {StatusCode}, Error: {Error}",
                response.StatusCode, errorContent);

            return FailFromResponse<int>(errorContent, (int)response.StatusCode);
        }
        catch (Exception ex)
        {
            await ReportFailureAsync(cancellationToken).ConfigureAwait(false);
            _logger.LogError(ex, "Error sending poll to Telegram API: {RedactedMessage}", TokenRedaction.RedactToken(ex));
            return ApiResult<int>.Fail(null, TokenRedaction.RedactToken(ex));
        }
    }

    /// <summary>
    /// Sends a media group (album) to a chat.
    /// </summary>
    /// <param name="chatId">Target chat identifier</param>
    /// <param name="items">List of media items (2-10 items)</param>
    /// <param name="cancellationToken">Cancellation token</param>
    /// <returns>A result carrying the message IDs of the sent media items if successful; otherwise a failed result.</returns>
    /// <exception cref="ArgumentException">Thrown when <paramref name="chatId"/> is invalid or <paramref name="items"/> has an invalid count or item.</exception>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="items"/> is <see langword="null"/>.</exception>
    public async Task<ApiResult<IList<int>>> SendMediaGroupAsync(long chatId, IList<MediaGroupItem> items, CancellationToken cancellationToken = default)
    {
        if (!ValidationUtility.IsValidTelegramChatId(chatId))
            throw new ArgumentException("Invalid chat ID", nameof(chatId));

        if (items == null)
            throw new ArgumentNullException(nameof(items));

        if (items.Count < TelegramApiClientConstants.MinMediaGroupItems
            || items.Count > TelegramApiClientConstants.MaxMediaGroupItems)
            throw new ArgumentException("Must provide 2-10 media items", nameof(items));

        if (items.Any(item => item == null || string.IsNullOrWhiteSpace(item.FileIdOrUrl)))
            throw new ArgumentException("Each item must have a valid FileIdOrUrl", nameof(items));

        if (!await TryAcquireCircuitAsync(TelegramApiClientConstants.SendMediaGroupMethod).ConfigureAwait(false))
        {
            return ApiResult<IList<int>>.Fail(null, TelegramApiClientConstants.CircuitOpenDescription);
        }

        try
        {
            var client = _httpClientFactory.GetTelegramClient();

            // A media group must go through sendMediaGroup in a single request;
            // sending items one-by-one produces separate messages instead of an album.
            var media = items.Select(item =>
            {
                var entry = new Dictionary<string, object>
                {
                    { "type", GetMediaFieldName(item.Type) },
                    { "media", item.FileIdOrUrl }
                };

                if (item.Caption != null)
                {
                    entry["caption"] = item.Caption;
                }

                return entry;
            }).ToArray();

            var payload = new Dictionary<string, object>
            {
                { "chat_id", chatId },
                { "media", media }
            };

            var json = JsonUtility.Serialize(payload);
            var content = new StringContent(json, Encoding.UTF8, TelegramApiClientConstants.JsonContentType);

            var url = string.Format(
                CultureInfo.InvariantCulture,
                TelegramApiClientConstants.BotApiUrlFormat,
                _botToken,
                TelegramApiClientConstants.SendMediaGroupMethod);
            var response = await client.PostAsync(url, content, cancellationToken).ConfigureAwait(false);
            await ReportResponseOutcomeAsync(response.StatusCode).ConfigureAwait(false);

            if (!response.IsSuccessStatusCode)
            {
                var errorContent = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                _logger.LogWarning("Media group send failed: Status={StatusCode}, Error={Error}",
                    response.StatusCode, errorContent);
                return FailFromResponse<IList<int>>(errorContent, (int)response.StatusCode);
            }

            var responseContent = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(responseContent);
            var root = doc.RootElement;

            var messageIds = new List<int>();

            if (root.TryGetProperty("ok", out var okElement) && okElement.GetBoolean() &&
                root.TryGetProperty("result", out var resultElement) &&
                resultElement.ValueKind == JsonValueKind.Array)
            {
                foreach (var message in resultElement.EnumerateArray())
                {
                    if (message.TryGetProperty("message_id", out var messageIdElement))
                    {
                        messageIds.Add(messageIdElement.GetInt32());
                    }
                }
            }

            _logger.LogInformation("Sent media group with {Count} items to chat {ChatId}", messageIds.Count, chatId);
            return ApiResult<IList<int>>.Ok(messageIds);
        }
        catch (OperationCanceledException)
        {
            // A timeout surfaces as TaskCanceledException too; only caller cancellation is reported as abandoned.
            await ReportFailureAsync(cancellationToken).ConfigureAwait(false);
            _logger.LogInformation("Media group send operation was cancelled");
            return ApiResult<IList<int>>.Fail(null, TelegramApiClientConstants.CancelledDescription);
        }
        catch (Exception ex)
        {
            await ReportFailureAsync(cancellationToken).ConfigureAwait(false);
            _logger.LogError(ex, "Error sending media group to Telegram API: {RedactedMessage}", TokenRedaction.RedactToken(ex));
            return ApiResult<IList<int>>.Fail(null, TokenRedaction.RedactToken(ex));
        }
    }

    /// <summary>
    /// Gets information about the bot itself.
    /// </summary>
    /// <returns>A result carrying the raw JSON response describing the bot; otherwise a failed result.</returns>
    public async Task<ApiResult<string>> GetMeAsync()
    {
        return await GetApiRequestAsync(TelegramApiClientConstants.GetMeMethod).ConfigureAwait(false);
    }

    /// <summary>
    /// Answers a callback query from an inline button press.
    /// </summary>
    /// <param name="callbackQueryId">The unique identifier of the callback query to answer.</param>
    /// <param name="notificationText">Optional text to display to the user as a notification.</param>
    /// <returns>A result whose value is <see langword="true"/> when Telegram accepts the answer; otherwise a failed result.</returns>
    /// <exception cref="ArgumentException">Thrown when <paramref name="callbackQueryId"/> or a supplied <paramref name="notificationText"/> is empty or consists only of white-space characters.</exception>
    public async Task<ApiResult<bool>> AnswerCallbackQueryAsync(string callbackQueryId, string? notificationText = null)
    {
        if (string.IsNullOrWhiteSpace(callbackQueryId))
            throw new ArgumentException("Callback query ID cannot be empty", nameof(callbackQueryId));

        if (notificationText != null && string.IsNullOrWhiteSpace(notificationText))
            throw new ArgumentException("Notification text cannot be empty", nameof(notificationText));

        var payload = new { callback_query_id = callbackQueryId, text = notificationText };
        return await SendApiRequestAsync(
            TelegramApiClientConstants.AnswerCallbackQueryMethod,
            payload).ConfigureAwait(false);
    }

    /// <summary>
    /// Sets the webhook URL for receiving updates.
    /// </summary>
    /// <param name="webhookUrl">The absolute URL to which Telegram sends updates.</param>
    /// <param name="secretToken">Optional secret token sent as <c>secret_token</c>; <see langword="null"/> or empty registers without one.</param>
    /// <returns>A result whose value is <see langword="true"/> when Telegram accepts the webhook; otherwise a failed result.</returns>
    /// <exception cref="ArgumentException">Thrown when <paramref name="webhookUrl"/> is empty or is not a valid URL, or when <paramref name="secretToken"/> is not a valid Telegram secret token.</exception>
    public async Task<ApiResult<bool>> SetWebhookAsync(string webhookUrl, string? secretToken = null)
    {
        if (string.IsNullOrWhiteSpace(webhookUrl) || !ValidationUtility.IsValidUrl(webhookUrl))
            throw new ArgumentException("Invalid webhook URL", nameof(webhookUrl));

        if (!string.IsNullOrEmpty(secretToken) && !WebhookSecretToken.IsValid(secretToken))
            throw new ArgumentException("Invalid webhook secret token", nameof(secretToken));

        object payload = string.IsNullOrEmpty(secretToken)
            ? new { url = webhookUrl }
            : new { url = webhookUrl, secret_token = secretToken };

        return await SendApiRequestAsync(TelegramApiClientConstants.SetWebhookMethod, payload).ConfigureAwait(false);
    }

    /// <summary>
    /// Removes the webhook (switches to polling mode).
    /// </summary>
    /// <returns>A result whose value is <see langword="true"/> when Telegram removes the webhook; otherwise a failed result.</returns>
    public async Task<ApiResult<bool>> RemoveWebhookAsync()
    {
        return await SendApiRequestAsync(
            TelegramApiClientConstants.SetWebhookMethod,
            new { url = string.Empty }).ConfigureAwait(false);
    }

    /// <summary>
    /// Sets the list of bot commands shown in the Telegram UI.
    /// </summary>
    /// <param name="commands">Collection of command name / description pairs.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>A result whose value is <see langword="true"/> when the request succeeded; otherwise a failed result.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="commands"/> is <see langword="null"/>.</exception>
    /// <exception cref="OperationCanceledException">Thrown when <paramref name="cancellationToken"/> is canceled before the request is sent.</exception>
    public async Task<ApiResult<bool>> SetMyCommandsAsync(IReadOnlyList<BotCommand> commands, CancellationToken cancellationToken = default)
    {
        if (commands == null)
            throw new ArgumentNullException(nameof(commands));

        if (commands.Any(command => command == null))
            throw new ArgumentException("Commands cannot contain null items", nameof(commands));

        if (commands.Any(command => string.IsNullOrWhiteSpace(command.Command)))
            throw new ArgumentException("Command name cannot be empty", nameof(commands));

        if (commands.Any(command => string.IsNullOrWhiteSpace(command.Description)))
            throw new ArgumentException("Command description cannot be empty", nameof(commands));

        cancellationToken.ThrowIfCancellationRequested();

        var payload = new
        {
            commands = commands.Select(c => new { command = c.Command, description = c.Description })
        };

        return await SendApiRequestAsync(
            TelegramApiClientConstants.SetMyCommandsMethod,
            payload,
            cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Fetches pending updates from Telegram using long polling.
    /// </summary>
    /// <param name="offset">Identifier of the first update to return; pass the last processed update ID + 1 to avoid duplicates.</param>
    /// <param name="timeoutSeconds">Long-polling timeout in seconds.</param>
    /// <param name="cancellationToken">Aborts the pending long poll. Cancellation surfaces as <see cref="OperationCanceledException"/>, not as a failed result.</param>
    /// <returns>A result carrying the raw update objects returned by Telegram; otherwise a failed result.</returns>
    public async Task<ApiResult<IReadOnlyList<JsonElement>>> GetUpdatesAsync(
        long offset = 0,
        int timeoutSeconds = TelegramApiClientConstants.DefaultGetUpdatesTimeoutSeconds,
        CancellationToken cancellationToken = default)
    {
        var method = string.Format(
            CultureInfo.InvariantCulture,
            TelegramApiClientConstants.GetUpdatesQueryStringFormat,
            offset,
            timeoutSeconds);
        var response = await GetApiRequestAsync(method, cancellationToken).ConfigureAwait(false);

        if (!response.Success)
            return ApiResult<IReadOnlyList<JsonElement>>.Fail(response.ErrorCode, response.Description);

        var json = response.Value;

        if (string.IsNullOrWhiteSpace(json))
            return ApiResult<IReadOnlyList<JsonElement>>.Ok(Array.Empty<JsonElement>());

        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            if (!root.TryGetProperty("ok", out var okElement) || !okElement.GetBoolean())
                return FailFromResponse<IReadOnlyList<JsonElement>>(json, null);

            if (!root.TryGetProperty("result", out var resultElement) || resultElement.ValueKind != JsonValueKind.Array)
                return ApiResult<IReadOnlyList<JsonElement>>.Ok(Array.Empty<JsonElement>());

            return ApiResult<IReadOnlyList<JsonElement>>.Ok(resultElement.EnumerateArray().Select(static element => element.Clone()).ToArray());
        }
        catch (JsonException ex)
        {
            _logger.LogError(ex, "Failed to parse getUpdates response");
            return ApiResult<IReadOnlyList<JsonElement>>.Fail(null, ex.Message);
        }
    }

    /// <summary>
    /// Gets information about a file stored on Telegram servers.
    /// </summary>
    /// <param name="fileId">File identifier to get info for</param>
    /// <param name="cancellationToken">Cancellation token</param>
    /// <returns>A result carrying the file information including file path and size; otherwise a failed result.</returns>
    /// <exception cref="ArgumentException">Thrown when <paramref name="fileId"/> is empty or consists only of white-space characters.</exception>
    public async Task<ApiResult<FileInfoResult>> GetFileAsync(string fileId, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(fileId))
            throw new ArgumentException("File ID cannot be empty", nameof(fileId));

        if (!await TryAcquireCircuitAsync(TelegramApiClientConstants.GetFileMethod).ConfigureAwait(false))
        {
            return ApiResult<FileInfoResult>.Fail(null, TelegramApiClientConstants.CircuitOpenDescription);
        }

        try
        {
            var client = _httpClientFactory.GetTelegramClient();
            var url = string.Format(
                CultureInfo.InvariantCulture,
                TelegramApiClientConstants.GetFileUrlFormat,
                _botToken,
                Uri.EscapeDataString(fileId));

            var response = await client.GetAsync(url, cancellationToken).ConfigureAwait(false);
            await ReportResponseOutcomeAsync(response.StatusCode).ConfigureAwait(false);

            if (response.IsSuccessStatusCode)
            {
                var responseContent = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                using var doc = JsonDocument.Parse(responseContent);
                var root = doc.RootElement;

                if (root.TryGetProperty("ok", out var okElement) && okElement.GetBoolean() &&
                    root.TryGetProperty("result", out var resultElement))
                {
                    var fileIdResult = resultElement.TryGetProperty("file_id", out var fileIdProp) ? fileIdProp.GetString() : null;
                    var fileUniqueId = resultElement.TryGetProperty("file_unique_id", out var fileUniqueIdProp) ? fileUniqueIdProp.GetString() : null;
                    var filePath = resultElement.TryGetProperty("file_path", out var filePathProp) ? filePathProp.GetString() : null;
                    var fileSize = resultElement.TryGetProperty("file_size", out var fileSizeProp) ? fileSizeProp.GetInt64() : 0L;
                    var createdAt = resultElement.TryGetProperty("created_at", out var createdAtProp) ?
                        DateTimeOffset.FromUnixTimeSeconds(createdAtProp.GetInt64()) : DateTimeOffset.UtcNow;

                    if (filePath != null)
                    {
                        return ApiResult<FileInfoResult>.Ok(new FileInfoResult(
                            fileIdResult ?? fileId,
                            fileUniqueId ?? string.Empty,
                            filePath,
                            fileSize,
                            createdAt
                        ));
                    }
                }
            }

            var errorContent = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            _logger.LogWarning("Failed to get file info for file_id: {FileId}, Status: {StatusCode}", fileId, response.StatusCode);
            return FailFromResponse<FileInfoResult>(errorContent, (int)response.StatusCode);
        }
        catch (OperationCanceledException)
        {
            // A timeout surfaces as TaskCanceledException too; only caller cancellation is reported as abandoned.
            await ReportFailureAsync(cancellationToken).ConfigureAwait(false);
            _logger.LogInformation("GetFile operation was cancelled for file_id: {FileId}", fileId);
            return ApiResult<FileInfoResult>.Fail(null, TelegramApiClientConstants.CancelledDescription);
        }
        catch (Exception ex)
        {
            await ReportFailureAsync(cancellationToken).ConfigureAwait(false);
            _logger.LogError(ex, "Error getting file info for file_id: {FileId}", fileId);
            return ApiResult<FileInfoResult>.Fail(null, TokenRedaction.RedactToken(ex));
        }
    }


    private static string GetMediaFieldName(MediaType type)
    {
        return type switch
        {
            MediaType.Photo => "photo",
            MediaType.Video => "video",
            MediaType.Audio => "audio",
            MediaType.Document => "document",
            _ => "photo"
        };
    }

    private async Task<ApiResult<bool>> SendApiRequestAsync<T>(string method, T payload, CancellationToken cancellationToken = default) where T : class
    {
        if (!await TryAcquireCircuitAsync(method).ConfigureAwait(false))
        {
            return ApiResult<bool>.Fail(null, TelegramApiClientConstants.CircuitOpenDescription);
        }

        try
        {
            var client = _httpClientFactory.GetTelegramClient();
            var url = string.Format(
                CultureInfo.InvariantCulture,
                TelegramApiClientConstants.BotApiUrlFormat,
                _botToken,
                method);

            var json = JsonUtility.Serialize(payload);
            var content = new StringContent(json, Encoding.UTF8, TelegramApiClientConstants.JsonContentType);

            // Determine if method is idempotent (safe to retry)
            var isIdempotent = IsIdempotentMethod(method);

            var response = await _retryHandler.ExecuteWithRetryAsync(
                client,
                url,
                content,
                method,
                isIdempotent,
                cancellationToken).ConfigureAwait(false);
            await ReportResponseOutcomeAsync(response.StatusCode).ConfigureAwait(false);

            if (response.IsSuccessStatusCode)
            {
                _logger.LogInformation("Telegram API call succeeded: {Method}", method);
                return ApiResult<bool>.Ok(true);
            }

            var errorContent = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            _logger.LogWarning("Telegram API call failed: {Method}, Status: {StatusCode}, Error: {Error}", method, response.StatusCode, errorContent);

            return FailFromResponse<bool>(errorContent, (int)response.StatusCode);
        }
        catch (TelegramRateLimitedException ex)
        {
            await ReportFailureAsync(cancellationToken).ConfigureAwait(false);
            _logger.LogWarning(ex, "Rate limited calling Telegram API method: {Method}", method);
            return ApiResult<bool>.Fail(TelegramApiClientConstants.RateLimitedErrorCode, TokenRedaction.RedactToken(ex));
        }
        catch (TelegramServerException ex)
        {
            await ReportFailureAsync(cancellationToken).ConfigureAwait(false);
            _logger.LogWarning(ex, "Server error calling Telegram API method: {Method}", method);
            return ApiResult<bool>.Fail((int)ex.StatusCode, TokenRedaction.RedactToken(ex));
        }
        catch (Exception ex)
        {
            await ReportFailureAsync(cancellationToken).ConfigureAwait(false);
            _logger.LogError(ex, "Error calling Telegram API method: {Method}. {RedactedMessage}", method, TokenRedaction.RedactToken(ex));
            return ApiResult<bool>.Fail(null, TokenRedaction.RedactToken(ex));
        }
    }

    private async Task<ApiResult<string>> GetApiRequestAsync(string method, CancellationToken cancellationToken = default)
    {
        if (!await TryAcquireCircuitAsync(method).ConfigureAwait(false))
        {
            return ApiResult<string>.Fail(null, TelegramApiClientConstants.CircuitOpenDescription);
        }

        try
        {
            var client = _httpClientFactory.GetTelegramClient();
            var url = string.Format(
                CultureInfo.InvariantCulture,
                TelegramApiClientConstants.BotApiUrlFormat,
                _botToken,
                method);

            // GET requests are generally idempotent
            var response = await _retryHandler.ExecuteGetWithRetryAsync(
                client,
                url,
                method,
                cancellationToken).ConfigureAwait(false);
            await ReportResponseOutcomeAsync(response.StatusCode).ConfigureAwait(false);

            if (response.IsSuccessStatusCode)
            {
                return ApiResult<string>.Ok(await response.Content.ReadAsStringAsync().ConfigureAwait(false));
            }

            var errorContent = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
            _logger.LogWarning("Telegram API GET call failed: {Method}, Status: {StatusCode}", method, response.StatusCode);

            return FailFromResponse<string>(errorContent, (int)response.StatusCode);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Caller cancellation is not an API failure: rethrow so the polling loop can stop without backing off.
            throw;
        }
        catch (TelegramRateLimitedException ex)
        {
            await ReportFailureAsync().ConfigureAwait(false);
            _logger.LogWarning(ex, "Rate limited calling Telegram API GET method: {Method}", method);
            return ApiResult<string>.Fail(TelegramApiClientConstants.RateLimitedErrorCode, TokenRedaction.RedactToken(ex));
        }
        catch (TelegramServerException ex)
        {
            await ReportFailureAsync().ConfigureAwait(false);
            _logger.LogWarning(ex, "Server error calling Telegram API GET method: {Method}", method);
            return ApiResult<string>.Fail((int)ex.StatusCode, TokenRedaction.RedactToken(ex));
        }
        catch (Exception ex)
        {
            await ReportFailureAsync().ConfigureAwait(false);
            _logger.LogError(ex, "Error calling Telegram API GET method: {Method}. {RedactedMessage}", method, TokenRedaction.RedactToken(ex));
            return ApiResult<string>.Fail(null, TokenRedaction.RedactToken(ex));
        }
    }

    /// <summary>
    /// Builds a failed <see cref="ApiResult{T}"/> from a Telegram response body. When the body is a Telegram error object,
    /// its <c>error_code</c> and <c>description</c> are used; otherwise the fallback code and the raw body are used.
    /// </summary>
    /// <typeparam name="T">The value type of the result.</typeparam>
    /// <param name="body">The response body, or <see langword="null"/> when there is none.</param>
    /// <param name="fallbackErrorCode">The error code to report when the body does not carry one.</param>
    /// <returns>A failed result describing the rejected request.</returns>
    private static ApiResult<T> FailFromResponse<T>(string? body, int? fallbackErrorCode)
    {
        var errorCode = fallbackErrorCode;
        var description = body;

        if (!string.IsNullOrWhiteSpace(body))
        {
            try
            {
                using var doc = JsonDocument.Parse(body);
                var root = doc.RootElement;

                if (root.TryGetProperty("error_code", out var codeElement) && codeElement.TryGetInt32(out var code))
                {
                    errorCode = code;
                }

                if (root.TryGetProperty("description", out var descriptionElement) && descriptionElement.ValueKind == JsonValueKind.String)
                {
                    description = descriptionElement.GetString();
                }
            }
            catch (JsonException)
            {
                // Non-JSON bodies (for example proxy error pages) keep the fallback code and the raw body as description.
            }
        }

        return ApiResult<T>.Fail(errorCode, description);
    }

    /// <summary>
    /// Asks the circuit breaker whether a Telegram API call may proceed.
    /// </summary>
    /// <param name="method">The Telegram API method about to be called (for logging).</param>
    /// <returns><see langword="true"/> if the call may proceed; otherwise <see langword="false"/>.</returns>
    private async Task<bool> TryAcquireCircuitAsync(string method)
    {
        if (_circuitBreaker is null || await _circuitBreaker.TryAcquireAsync().ConfigureAwait(false))
        {
            return true;
        }

        _logger.LogWarning("Telegram API circuit is open; skipping call to {Method}", method);
        return false;
    }

    /// <summary>
    /// Reports the outcome of a Telegram HTTP response to the circuit breaker. Rate limiting (429) and server errors (5xx)
    /// indicate degradation; any other response means the API answered and counts as healthy.
    /// </summary>
    /// <param name="statusCode">The HTTP status code returned by Telegram.</param>
    /// <returns>A <see cref="Task"/> representing the asynchronous operation.</returns>
    private async Task ReportResponseOutcomeAsync(HttpStatusCode statusCode)
    {
        if (_circuitBreaker is null)
        {
            return;
        }

        var isDegraded = statusCode == HttpStatusCode.TooManyRequests || (int)statusCode >= (int)HttpStatusCode.InternalServerError;

        if (isDegraded)
        {
            await _circuitBreaker.RecordFailureAsync().ConfigureAwait(false);
        }
        else
        {
            await _circuitBreaker.RecordSuccessAsync().ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Reports a transport-level failure (network error, timeout or exhausted retries) to the circuit breaker.
    /// When the caller cancelled the operation, the call is reported as abandoned instead, so that it is not
    /// counted as an API failure but still frees a half-open probe slot.
    /// </summary>
    /// <param name="cancellationToken">The token supplied by the caller for the operation.</param>
    /// <returns>A <see cref="Task"/> representing the asynchronous operation.</returns>
    private async Task ReportFailureAsync(CancellationToken cancellationToken = default)
    {
        if (_circuitBreaker is null)
        {
            return;
        }

        if (cancellationToken.IsCancellationRequested)
        {
            _circuitBreaker.RecordAbandoned();
            return;
        }

        await _circuitBreaker.RecordFailureAsync().ConfigureAwait(false);
    }

    /// <summary>
    /// Determines if a Telegram API method is idempotent (safe to retry).
    /// </summary>
    /// <param name="method">The Telegram API method name.</param>
    /// <returns>True if the method is idempotent, false otherwise.</returns>
    private bool IsIdempotentMethod(string method)
    {
        // Methods that modify state and should not be retried blindly
        if (TelegramApiClientConstants.NonIdempotentMethods.Contains(method))
            return false;

        // Methods that are generally safe to retry (idempotent)
        if (TelegramApiClientConstants.IdempotentMethods.Contains(method))
            return true;

        // Default to non-idempotent for safety (don't retry methods that modify state)
        return false;
    }
}

// Dummy logger for demonstration when DI logger not available
internal sealed class ConsoleLogger<T> : ILogger<T>
{
    IDisposable? ILogger.BeginScope<TState>(TState state) => new NullDisposable();

    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
    {
        Console.WriteLine($"[{logLevel}] {formatter(state, exception)}");
    }
}

internal sealed class NullDisposable : IDisposable { public void Dispose() { } }
