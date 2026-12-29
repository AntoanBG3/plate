using System.Buffers.Binary;
using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Plate.Web.Features.Push;

/// <summary>
/// What goes to a browser's push service: the text encrypted so that only the browser can read it (RFC 8291), and a
/// token that proves which server sends it (VAPID, RFC 8292). .NET has every part of both, so there is no library.
/// </summary>
public static class WebPushMessage
{
    private const int KeyLength = 65;
    private const int SecretLength = 16;
    private const int SaltLength = 16;
    private const int TagLength = 16;
    private const int RecordSize = 4096;

    /// <summary>Whether a browser's keys can be used: a point on P-256 and a 16-byte secret.</summary>
    public static bool AreKeysValid(string p256dh, string auth)
    {
        try
        {
            if (Base64Url.DecodeFromChars(auth).Length != SecretLength)
            {
                return false;
            }

            using var key = Import(Base64Url.DecodeFromChars(p256dh));
            return true;
        }
        catch (Exception ex) when (ex is FormatException or CryptographicException or ArgumentException)
        {
            return false;
        }
    }

    public static byte[] Encrypt(byte[] text, string p256dh, string auth)
    {
        using var sender = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        return Encrypt(text, p256dh, auth, sender, RandomNumberGenerator.GetBytes(SaltLength));
    }

    /// <summary>With a given key and salt, for the RFC's own example; a real message needs new ones every time.</summary>
    internal static byte[] Encrypt(byte[] text, string p256dh, string auth, ECDiffieHellman sender, byte[] salt)
    {
        var receiverKey = Base64Url.DecodeFromChars(p256dh);
        var senderKey = PublicKey(sender.ExportParameters(false));
        using var receiver = Import(receiverKey);
        var shared = sender.DeriveRawSecretAgreement(receiver.PublicKey);

        byte[] info = [.. "WebPush: info\0"u8, .. receiverKey, .. senderKey];
        var secret = HKDF.DeriveKey(HashAlgorithmName.SHA256, shared, 32, Base64Url.DecodeFromChars(auth), info);
        var key = HKDF.DeriveKey(HashAlgorithmName.SHA256, secret, 16, salt, "Content-Encoding: aes128gcm\0"u8.ToArray());
        var nonce = HKDF.DeriveKey(HashAlgorithmName.SHA256, secret, 12, salt, "Content-Encoding: nonce\0"u8.ToArray());

        // Header: salt, record size, the length of the sender's key and the key. One record, which 0x02 marks as the last.
        var header = SaltLength + 4 + 1 + KeyLength;
        byte[] plain = [.. text, 2];
        var message = new byte[header + plain.Length + TagLength];
        salt.CopyTo(message, 0);
        BinaryPrimitives.WriteInt32BigEndian(message.AsSpan(SaltLength), RecordSize);
        message[SaltLength + 4] = KeyLength;
        senderKey.CopyTo(message, SaltLength + 5);
        using var aes = new AesGcm(key, TagLength);
        aes.Encrypt(nonce, plain, message.AsSpan(header, plain.Length), message.AsSpan(header + plain.Length));
        return message;
    }

    /// <summary>The Authorization header for one push service: a JWT signed with the app's key, good for 12 hours.</summary>
    public static string Authorization(Uri endpoint, ECDsa key, string subject, DateTimeOffset now)
    {
        var claims = JsonSerializer.SerializeToUtf8Bytes(new Dictionary<string, object>
        {
            ["aud"] = endpoint.GetLeftPart(UriPartial.Authority),
            ["exp"] = now.AddHours(12).ToUnixTimeSeconds(),
            ["sub"] = subject,
        });
        var content = $"{Base64Url.EncodeToString("""{"typ":"JWT","alg":"ES256"}"""u8)}.{Base64Url.EncodeToString(claims)}";
        var signature = key.SignData(Encoding.ASCII.GetBytes(content), HashAlgorithmName.SHA256);
        return $"vapid t={content}.{Base64Url.EncodeToString(signature)}, k={PublicKey(key)}";
    }

    /// <summary>The app's public key as browsers take it when they subscribe.</summary>
    public static string PublicKey(ECDsa key) => Base64Url.EncodeToString(PublicKey(key.ExportParameters(false)));

    private static byte[] PublicKey(ECParameters key) => [4, .. key.Q.X!, .. key.Q.Y!];

    private static ECDiffieHellman Import(byte[] point)
    {
        if (point.Length != KeyLength || point[0] != 4)
        {
            throw new CryptographicException("Not an uncompressed P-256 point.");
        }

        return ECDiffieHellman.Create(new ECParameters
        {
            Curve = ECCurve.NamedCurves.nistP256,
            Q = new ECPoint { X = point[1..33], Y = point[33..] },
        });
    }
}
