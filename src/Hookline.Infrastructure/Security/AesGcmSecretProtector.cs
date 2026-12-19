using System.Security.Cryptography;
using System.Text;
using Hookline.Application.Abstractions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Hookline.Infrastructure.Security;

/// <summary>
/// AES-256-GCM with a random nonce per secret. The stored value is
/// "v1." + base64(nonce[12] | tag[16] | ciphertext), so the format can be versioned later
/// without guessing at old rows. GCM is used rather than CBC because it authenticates the
/// ciphertext: a tampered row fails to decrypt instead of decrypting into a wrong key.
/// </summary>
public sealed class AesGcmSecretProtector : ISecretProtector
{
    private const string Prefix = "v1.";
    private const int NonceSize = 12;
    private const int TagSize = 16;
    private const string DevelopmentKey = "hookline-development-only-key-32b!";

    private readonly byte[] _key;

    public AesGcmSecretProtector(IOptions<SecurityOptions> options, ILogger<AesGcmSecretProtector> logger)
    {
        var configured = options.Value.EncryptionKey;

        if (string.IsNullOrWhiteSpace(configured))
        {
            _key = SHA256.HashData(Encoding.UTF8.GetBytes(DevelopmentKey));
            logger.LogWarning(
                "Security:EncryptionKey is not set. Endpoint secrets are encrypted with a development key; set a base64 32 byte key in production.");
            return;
        }

        _key = Convert.FromBase64String(configured);
        if (_key.Length != 32)
        {
            throw new InvalidOperationException("Security:EncryptionKey must be a base64 encoded 32 byte key.");
        }
    }

    public string Protect(string plaintext)
    {
        ArgumentNullException.ThrowIfNull(plaintext);

        var plainBytes = Encoding.UTF8.GetBytes(plaintext);
        var nonce = new byte[NonceSize];
        RandomNumberGenerator.Fill(nonce);

        var cipher = new byte[plainBytes.Length];
        var tag = new byte[TagSize];

        using var aes = new AesGcm(_key, TagSize);
        aes.Encrypt(nonce, plainBytes, cipher, tag);

        var payload = new byte[NonceSize + TagSize + cipher.Length];
        nonce.CopyTo(payload, 0);
        tag.CopyTo(payload, NonceSize);
        cipher.CopyTo(payload, NonceSize + TagSize);

        return Prefix + Convert.ToBase64String(payload);
    }

    public string Unprotect(string cipherText)
    {
        if (string.IsNullOrWhiteSpace(cipherText))
        {
            throw new CryptographicException("Empty secret.");
        }

        if (!cipherText.StartsWith(Prefix, StringComparison.Ordinal))
        {
            throw new CryptographicException("Unknown secret format.");
        }

        var payload = Convert.FromBase64String(cipherText[Prefix.Length..]);
        if (payload.Length <= NonceSize + TagSize)
        {
            throw new CryptographicException("Secret payload is truncated.");
        }

        var nonce = payload.AsSpan(0, NonceSize);
        var tag = payload.AsSpan(NonceSize, TagSize);
        var cipher = payload.AsSpan(NonceSize + TagSize);

        var plain = new byte[cipher.Length];
        using var aes = new AesGcm(_key, TagSize);
        aes.Decrypt(nonce, cipher, tag, plain);

        return Encoding.UTF8.GetString(plain);
    }
}
