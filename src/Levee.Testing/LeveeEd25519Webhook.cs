using System.Globalization;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;

namespace Levee.Testing;

/// <summary>
/// A delivery signed as a vendor that signs with Ed25519 signs it (Telnyx, Discord), for a test that posts to a Host's
/// webhook route (<c>o.Webhook&lt;TSource&gt;</c> in <c>AddLeveeHost</c>) at the Host's own time: verified by <c>InboundSignatures.Ed25519</c> as production's is. .NET
/// signs no Ed25519, and a vector kept from the vendor is outside the five-minute window minutes after it was signed. For a
/// test's own key only: it isn't constant time.
/// </summary>
public static class LeveeEd25519Webhook
{
    private static readonly BigInteger P = BigInteger.Pow(2, 255) - 19;
    private static readonly BigInteger L = BigInteger.Pow(2, 252) + BigInteger.Parse("27742317777372353535851937790883648493", CultureInfo.InvariantCulture);
    private static readonly BigInteger D = Mod(-121665 * Inverse(121666));
    private static readonly (BigInteger X, BigInteger Y) Base = (
        BigInteger.Parse("15112221349535400772501151409588531511454012693041857206046113283949847762202", CultureInfo.InvariantCulture),
        Mod(4 * Inverse(5)));

    /// <summary>The public key (32 bytes) of <paramref name="privateKey"/>, a 32-byte seed: what the connection is given, as the vendor publishes its own.</summary>
    public static byte[] PublicKey(byte[] privateKey)
    {
        var (scalar, _) = Expand(privateKey);
        return Encode(Multiply(scalar, Base));
    }

    /// <summary>
    /// A POST of <paramref name="body"/> (JSON) to <paramref name="path"/>, signed with <paramref name="privateKey"/> over
    /// <c>{timestamp}{separator}{body}</c>, as <c>InboundSignatures.Ed25519</c> verifies it with the same headers, encoding and
    /// separator, the timestamp in seconds as sent at <paramref name="at"/> (now when null).
    /// </summary>
    public static HttpRequestMessage Delivery(string path, byte[] privateKey, string body, string signatureHeader, InboundSignatureText signatureText,
        string timestampHeader, string separator, DateTimeOffset? at = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(body);
        ArgumentException.ThrowIfNullOrWhiteSpace(signatureHeader);
        ArgumentException.ThrowIfNullOrWhiteSpace(timestampHeader);
        ArgumentNullException.ThrowIfNull(separator);
        var timestamp = (at ?? DateTimeOffset.UtcNow).ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
        var signature = Sign(privateKey, Encoding.UTF8.GetBytes($"{timestamp}{separator}{body}"));
        return new HttpRequestMessage(HttpMethod.Post, path)
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json"),
            Headers =
            {
                { signatureHeader, signatureText == InboundSignatureText.Hex ? Convert.ToHexStringLower(signature) : Convert.ToBase64String(signature) },
                { timestampHeader, timestamp },
            },
        };
    }

    /// <summary>RFC 8032 §5.1.6: <paramref name="message"/> signed with the seed <paramref name="privateKey"/>.</summary>
    internal static byte[] Sign(byte[] privateKey, byte[] message)
    {
        var (scalar, prefix) = Expand(privateKey);
        var publicKey = Encode(Multiply(scalar, Base));
        var r = Reduce(SHA512.HashData([.. prefix, .. message]));
        var encodedR = Encode(Multiply(r, Base));
        var k = Reduce(SHA512.HashData([.. encodedR, .. publicKey, .. message]));
        var s = (r + k * scalar) % L;
        return [.. encodedR, .. Little(s)];
    }

    private static (BigInteger Scalar, byte[] Prefix) Expand(byte[] privateKey)
    {
        ArgumentNullException.ThrowIfNull(privateKey);
        if (privateKey.Length != 32)
        {
            throw new ArgumentException("An Ed25519 private key is its 32-byte seed.", nameof(privateKey));
        }
        var hash = SHA512.HashData(privateKey);
        hash[0] &= 248;
        hash[31] &= 127;
        hash[31] |= 64;
        return (new BigInteger(hash.AsSpan(0, 32), isUnsigned: true), hash[32..]);
    }

    private static BigInteger Reduce(byte[] hash) => new BigInteger(hash, isUnsigned: true) % L;

    private static byte[] Little(BigInteger value)
    {
        var bytes = new byte[32];
        value.TryWriteBytes(bytes, out _, isUnsigned: true);
        return bytes;
    }

    private static byte[] Encode((BigInteger X, BigInteger Y) point)
    {
        var bytes = Little(point.Y);
        bytes[31] |= (byte)(point.X.IsEven ? 0 : 0x80);
        return bytes;
    }

    private static (BigInteger X, BigInteger Y) Multiply(BigInteger scalar, (BigInteger X, BigInteger Y) point)
    {
        (BigInteger X, BigInteger Y) sum = (0, 1);
        for (; scalar > 0; scalar >>= 1)
        {
            if (!scalar.IsEven)
            {
                sum = Add(sum, point);
            }
            point = Add(point, point);
        }
        return sum;
    }

    // The twisted Edwards addition, complete for every pair of points on the curve.
    private static (BigInteger X, BigInteger Y) Add((BigInteger X, BigInteger Y) a, (BigInteger X, BigInteger Y) b)
    {
        var t = Mod(D * a.X * b.X * a.Y * b.Y);
        return (Mod((a.X * b.Y + b.X * a.Y) * Inverse(1 + t)), Mod((a.Y * b.Y + a.X * b.X) * Inverse(1 - t)));
    }

    private static BigInteger Inverse(BigInteger value) => BigInteger.ModPow(Mod(value), P - 2, P);

    private static BigInteger Mod(BigInteger value) => (value % P + P) % P;
}
