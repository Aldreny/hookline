namespace Hookline.Infrastructure.Security;

/// <summary>
/// Key material for encrypting endpoint signing secrets at rest. In production this comes from
/// an environment variable; losing it means every stored secret has to be rotated.
/// </summary>
public sealed class SecurityOptions
{
    public const string SectionName = "Security";

    /// <summary>Base64 encoded 32 byte AES key.</summary>
    public string? EncryptionKey { get; set; }
}
