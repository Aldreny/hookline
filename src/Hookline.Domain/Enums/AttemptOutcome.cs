namespace Hookline.Domain.Enums;

/// <summary>
/// How a single HTTP attempt ended. Kept separate from the delivery status so the
/// attempt log can explain *why* a retry happened.
/// </summary>
public enum AttemptOutcome
{
    Succeeded = 0,
    HttpError = 1,
    Timeout = 2,
    NetworkError = 3
}
