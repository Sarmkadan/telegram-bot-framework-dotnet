#nullable enable

// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =============================================================================

namespace TelegramBotFramework.Integration;

/// <summary>
/// Outcome of parsing and validating a raw webhook request body.
/// </summary>
public enum WebhookParseStatus
{
    /// <summary>The secret token matched (or none is configured) and the payload is a valid update.</summary>
    Valid = 0,

    /// <summary>The secret token is missing or does not match <see cref="WebhookOptions.SecretToken"/>.</summary>
    InvalidSecretToken = 1,

    /// <summary>The payload is not valid JSON or is not a recognised Telegram update.</summary>
    MalformedPayload = 2
}
