using System.Security.Cryptography;
using System.Text;

namespace PolyPane.Core.Traceability.Relay;

/// <summary>
/// Feishu encrypts event bodies with AES-256-CBC. The key is the SHA256 of the configured
/// encrypt key, the first 16 bytes of the decoded payload are the IV, and the remainder is
/// PKCS7 padded ciphertext. The signature still covers the encrypted body, so verification
/// happens before decryption.
/// </summary>
public static class FeishuPayloadCipher
{
    public static bool TryDecrypt(string encryptKey, string payload, out string plaintext)
    {
        plaintext = string.Empty;
        if (string.IsNullOrEmpty(encryptKey) || string.IsNullOrEmpty(payload))
        {
            return false;
        }

        byte[] cipher;
        try
        {
            cipher = Convert.FromBase64String(payload);
        }
        catch (FormatException)
        {
            return false;
        }

        if (cipher.Length <= 16 || cipher.Length % 16 != 0)
        {
            return false;
        }

        using var aes = Aes.Create();
        aes.Key = SHA256.HashData(Encoding.UTF8.GetBytes(encryptKey));
        aes.Mode = CipherMode.CBC;
        aes.Padding = PaddingMode.PKCS7;
        aes.IV = cipher[..16];

        try
        {
            var plain = aes.CreateDecryptor().TransformFinalBlock(cipher, 16, cipher.Length - 16);
            plaintext = Encoding.UTF8.GetString(plain);
            return true;
        }
        catch (CryptographicException)
        {
            return false;
        }
    }

    /// <summary>Only used by tests and local trials to build a payload Feishu would send.</summary>
    public static string Encrypt(string encryptKey, string plaintext)
    {
        using var aes = Aes.Create();
        aes.Key = SHA256.HashData(Encoding.UTF8.GetBytes(encryptKey));
        aes.Mode = CipherMode.CBC;
        aes.Padding = PaddingMode.PKCS7;
        aes.GenerateIV();
        var body = aes.CreateEncryptor().TransformFinalBlock(
            Encoding.UTF8.GetBytes(plaintext), 0, Encoding.UTF8.GetByteCount(plaintext));
        var payload = new byte[aes.IV.Length + body.Length];
        aes.IV.CopyTo(payload, 0);
        body.CopyTo(payload, aes.IV.Length);
        return Convert.ToBase64String(payload);
    }
}
