using System.Security.Cryptography;
using System.Text;

namespace SecureChat.API.Services;

public interface IEncryptionService
{
    string Encrypt(string plaintext);
    string Decrypt(string ciphertext);
}

/// <summary>
/// AES-256-GCM encryption for messages at rest.
/// Each encryption call generates a fresh 96-bit nonce; the result is
/// nonce (12 bytes) + tag (16 bytes) + ciphertext, base64-encoded.
/// </summary>
public class EncryptionService : IEncryptionService
{
    private readonly byte[] _key;

    public EncryptionService(IConfiguration config)
    {
        var keyBase64 = config["Encryption:Key"]
            ?? throw new InvalidOperationException("Encryption key not configured.");

        _key = Convert.FromBase64String(keyBase64);
        if (_key.Length != 32)
            throw new InvalidOperationException("Encryption key must be 256 bits (32 bytes).");
    }

    public string Encrypt(string plaintext)
    {
        var nonce = new byte[AesGcm.NonceByteSizes.MaxSize]; // 12 bytes
        RandomNumberGenerator.Fill(nonce);

        var plaintextBytes = Encoding.UTF8.GetBytes(plaintext);
        var ciphertext     = new byte[plaintextBytes.Length];
        var tag            = new byte[AesGcm.TagByteSizes.MaxSize]; // 16 bytes

        using var aes = new AesGcm(_key, tag.Length);
        aes.Encrypt(nonce, plaintextBytes, ciphertext, tag);

        // Layout: [nonce 12B][tag 16B][ciphertext]
        var combined = new byte[nonce.Length + tag.Length + ciphertext.Length];
        Buffer.BlockCopy(nonce,       0, combined, 0,                       nonce.Length);
        Buffer.BlockCopy(tag,         0, combined, nonce.Length,             tag.Length);
        Buffer.BlockCopy(ciphertext,  0, combined, nonce.Length + tag.Length, ciphertext.Length);

        return Convert.ToBase64String(combined);
    }

    public string Decrypt(string base64Ciphertext)
    {
        var combined   = Convert.FromBase64String(base64Ciphertext);
        var nonceLen   = AesGcm.NonceByteSizes.MaxSize;
        var tagLen     = AesGcm.TagByteSizes.MaxSize;

        var nonce      = combined[..nonceLen];
        var tag        = combined[nonceLen..(nonceLen + tagLen)];
        var ciphertext = combined[(nonceLen + tagLen)..];
        var plaintext  = new byte[ciphertext.Length];

        using var aes = new AesGcm(_key, tagLen);
        aes.Decrypt(nonce, ciphertext, tag, plaintext);

        return Encoding.UTF8.GetString(plaintext);
    }
}
