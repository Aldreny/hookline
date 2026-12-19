namespace Hookline.Domain.Events;

/// <summary>
/// Endpoint subscriptions are a comma separated list of patterns. A pattern is an exact
/// event type ("order.paid"), a prefix wildcard ("order.*") or "*" for everything.
/// Matching is deliberately simple and case sensitive: event types are part of a
/// producer's contract and silently folding case would hide typos.
/// </summary>
public static class EventTypeMatcher
{
    public const string All = "*";

    public static bool Matches(string? patterns, string eventType)
    {
        if (string.IsNullOrWhiteSpace(patterns) || string.IsNullOrWhiteSpace(eventType))
        {
            return false;
        }

        foreach (var raw in patterns.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (raw == All || raw == eventType)
            {
                return true;
            }

            if (raw.EndsWith(".*", StringComparison.Ordinal))
            {
                var prefix = raw[..^1];
                if (eventType.StartsWith(prefix, StringComparison.Ordinal))
                {
                    return true;
                }
            }
        }

        return false;
    }

    public static bool IsValidPatternList(string? patterns)
    {
        if (string.IsNullOrWhiteSpace(patterns))
        {
            return false;
        }

        foreach (var raw in patterns.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (raw == All)
            {
                continue;
            }

            var candidate = raw.EndsWith(".*", StringComparison.Ordinal) ? raw[..^2] : raw;
            if (candidate.Length == 0 || !candidate.All(c => char.IsLetterOrDigit(c) || c is '.' or '_' or '-'))
            {
                return false;
            }
        }

        return true;
    }
}
