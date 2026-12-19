namespace Hookline.Application.Abstractions;

/// <summary>
/// Encrypts endpoint signing secrets at rest. The database stores cipher text only; the
/// dispatcher decrypts in memory to sign, and the plaintext is shown to the operator once,
/// at creation or rotation.
/// </summary>
public interface ISecretProtector
{
    string Protect(string plaintext);

    string Unprotect(string cipherText);
}
