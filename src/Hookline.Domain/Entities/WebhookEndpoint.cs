using Hookline.Domain.Common;
using Hookline.Domain.Events;

namespace Hookline.Domain.Entities;

/// <summary>
/// A subscriber: where deliveries go, which event types it wants, and the secrets used to
/// sign them. Secrets are stored encrypted (the cipher text lives here, the plaintext never
/// touches the database) and rotation keeps the old one usable for a bounded window.
/// </summary>
public class WebhookEndpoint : Entity
{
    public string Name { get; set; } = string.Empty;

    public string Url { get; set; } = string.Empty;

    /// <summary>Comma separated subscription patterns; "*" means everything.</summary>
    public string EventTypes { get; set; } = EventTypeMatcher.All;

    public bool IsActive { get; set; } = true;

    /// <summary>Encrypted current signing secret.</summary>
    public string SecretCipher { get; set; } = string.Empty;

    /// <summary>Encrypted previous secret, present only during a rotation window.</summary>
    public string? PreviousSecretCipher { get; set; }

    public DateTime? PreviousSecretExpiresAt { get; set; }

    /// <summary>Attempts a delivery to this endpoint gets before it is dead lettered.</summary>
    public int MaxAttempts { get; set; } = 10;

    /// <summary>How long a previous secret keeps signing after a rotation.</summary>
    public TimeSpan RotationWindow { get; set; } = TimeSpan.FromHours(24);

    public static WebhookEndpoint Create(
        string name,
        string url,
        string eventTypes,
        string secretCipher,
        int maxAttempts,
        DateTime now)
    {
        var endpoint = new WebhookEndpoint
        {
            Name = ValidateName(name),
            Url = ValidateUrl(url),
            EventTypes = ValidateEventTypes(eventTypes),
            SecretCipher = RequireSecret(secretCipher),
            MaxAttempts = ValidateMaxAttempts(maxAttempts),
            IsActive = true,
            CreatedAt = now,
            UpdatedAt = now
        };

        return endpoint;
    }

    public void UpdateDetails(string name, string url, string eventTypes, DateTime now)
    {
        Name = ValidateName(name);
        Url = ValidateUrl(url);
        EventTypes = ValidateEventTypes(eventTypes);
        Touch(now);
    }

    /// <summary>
    /// Starts a rotation: the current secret becomes the previous one and keeps signing until
    /// the window closes, so a subscriber can update its configuration without dropping deliveries.
    /// </summary>
    public void RotateSecret(string newSecretCipher, DateTime now)
    {
        if (string.IsNullOrWhiteSpace(newSecretCipher))
        {
            throw new ValidationException("The new secret is required.");
        }

        PreviousSecretCipher = SecretCipher;
        PreviousSecretExpiresAt = now.Add(RotationWindow);
        SecretCipher = newSecretCipher;
        Touch(now);
    }

    /// <summary>Returns true when an expired previous secret was dropped.</summary>
    public bool ClearExpiredPreviousSecret(DateTime now)
    {
        if (PreviousSecretCipher is null || PreviousSecretExpiresAt is null)
        {
            return false;
        }

        if (PreviousSecretExpiresAt > now)
        {
            return false;
        }

        PreviousSecretCipher = null;
        PreviousSecretExpiresAt = null;
        Touch(now);
        return true;
    }

    public bool IsPreviousSecretUsable(DateTime now) =>
        PreviousSecretCipher is not null && PreviousSecretExpiresAt is not null && PreviousSecretExpiresAt > now;

    public void SetActive(bool active, DateTime now)
    {
        IsActive = active;
        Touch(now);
    }

    public bool SubscribesTo(string eventType) => IsActive && EventTypeMatcher.Matches(EventTypes, eventType);

    private static string ValidateName(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            throw new ValidationException("Endpoint name is required.");
        }

        var trimmed = name.Trim();
        if (trimmed.Length > 120)
        {
            throw new ValidationException("Endpoint name must be 120 characters or fewer.");
        }

        return trimmed;
    }

    private static string ValidateUrl(string url)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            throw new ValidationException("Endpoint URL is required.");
        }

        if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out var parsed) ||
            (parsed.Scheme != Uri.UriSchemeHttp && parsed.Scheme != Uri.UriSchemeHttps))
        {
            throw new ValidationException("Endpoint URL must be an absolute http or https URL.");
        }

        return parsed.ToString();
    }

    private static string ValidateEventTypes(string eventTypes)
    {
        if (!EventTypeMatcher.IsValidPatternList(eventTypes))
        {
            throw new ValidationException("Event types must be a comma separated list of types, prefixes ending in .* or \"*\".");
        }

        return string.Join(',', eventTypes.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
    }

    private static string RequireSecret(string secretCipher)
    {
        if (string.IsNullOrWhiteSpace(secretCipher))
        {
            throw new ValidationException("A signing secret is required.");
        }

        return secretCipher;
    }

    private static int ValidateMaxAttempts(int maxAttempts)
    {
        if (maxAttempts is < 1 or > 25)
        {
            throw new ValidationException("Max attempts must be between 1 and 25.");
        }

        return maxAttempts;
    }
}
