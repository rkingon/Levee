using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace Levee.Http;

/// <summary>
/// The idempotency key a vendor is sent for a send id made in a scope: two scopes' equal send ids are two keys, so tenants
/// sharing one vendor account never name each other's sends, and a send id within one scope is always the same key. Keyed by
/// the installation's secret, so the key says nothing of the scope or the send id to whoever reads it; a UUID (RFC 9562's
/// version 8), 36 characters whatever the send id's length, so it's within every vendor's limit and taken where a vendor
/// wants a UUID.
/// </summary>
internal static class VendorKey
{
    // Every key ever sent depends on these bytes: the encoding is frozen, and its vectors are tested.
    private static readonly byte[] Domain = "levee.vendor-key.1"u8.ToArray();

    private static readonly UTF8Encoding Strict = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    /// <summary>
    /// Refuses a send id that isn't well-formed text where it's handed to Levee: UTF-8 writes an unpaired surrogate as it
    /// writes U+FFFD, so two such send ids would be one key at the vendor, one act for two sends.
    /// </summary>
    public static void Hold(string sendId, string parameter)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sendId, parameter);
        try
        {
            Strict.GetByteCount(sendId);
        }
        catch (EncoderFallbackException)
        {
            throw new ArgumentException("A send id is well-formed text: this one holds an unpaired surrogate, which its vendor's key can't tell from another's. "
                + "Fix: make the send id of what durably names the send (its ids), never text cut mid-character.", parameter);
        }
    }

    public static string Of(byte[] secret, WorkScope scope, string sendId)
    {
        ArgumentNullException.ThrowIfNull(secret);
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(sendId);
        var (kind, name) = scope switch
        {
            { Key: { } key } => ("scope", key),
            { Parent: { } parent } => ("parent", parent),
            { Unscoped: true } => ("unscoped", ""),
            _ => ("platform", ""),
        };
        using var message = new MemoryStream();
        Span<byte> length = stackalloc byte[4];
        // A holder's send is its own, and one reaching every holder's is neither a holder's nor one holding none, as the once
        // markers key them: equal send ids under each are distinct vendor keys. A send holding none keeps the key it had before holders.
        byte[][] fields = scope switch
        {
            { Holder: { } holder } => [Domain, Encoding.UTF8.GetBytes(kind), Encoding.UTF8.GetBytes(name), "holder"u8.ToArray(), Encoding.UTF8.GetBytes(holder), Encoding.UTF8.GetBytes(sendId)],
            { EveryHolder: true } => [Domain, Encoding.UTF8.GetBytes(kind), Encoding.UTF8.GetBytes(name), "every-holder"u8.ToArray(), Encoding.UTF8.GetBytes(sendId)],
            _ => [Domain, Encoding.UTF8.GetBytes(kind), Encoding.UTF8.GetBytes(name), Encoding.UTF8.GetBytes(sendId)],
        };
        foreach (var field in fields)
        {
            BinaryPrimitives.WriteInt32BigEndian(length, field.Length);
            message.Write(length);
            message.Write(field);
        }
        var mac = HMACSHA256.HashData(secret, message.ToArray());
        mac[6] = (byte)((mac[6] & 0x0F) | 0x80);
        mac[8] = (byte)((mac[8] & 0x3F) | 0x80);
        var hex = Convert.ToHexStringLower(mac, 0, 16);
        return $"{hex[..8]}-{hex[8..12]}-{hex[12..16]}-{hex[16..20]}-{hex[20..32]}";
    }
}

/// <summary>
/// A keyring of one secret, fixed: a test's, where no database keeps the installation's. Its secret is public, so nothing that
/// ships registers it (Levee.Testing is a test's alone, LEVEE002).
/// </summary>
internal sealed class FixedVendorKeyring(byte[] secret) : IVendorKeyring
{
    public static readonly FixedVendorKeyring Testing = new(SHA256.HashData("levee.testing.vendor-key"u8));

    public byte[] Secret => secret;

    public Task<Result<byte[]>> SecretAsync(ICallContext call, CancellationToken ct) => Task.FromResult<Result<byte[]>>(secret);
}
