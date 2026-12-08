using System.Numerics;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;

namespace Levee;

/// <summary>
/// Ed25519 verification as RFC 8032 §5.1.7 specifies it, over GF(2^255 - 19) in five 51-bit limbs. .NET has no Ed25519 of
/// its own, and verifying a vendor's delivery is too small a need to take a package (or a native library) into core for.
/// Strict as libsodium's <c>crypto_sign_verify_detached</c>: S below the group's order, the key and R each a canonical
/// point of more than small order, and the cofactorless equation. Every input is public (a vendor's key, its signature, the
/// message), so nothing here runs in constant time.
/// </summary>
internal static class Ed25519
{
    public const int KeyBytes = 32;

    public const int SignatureBytes = 64;

    private const ulong Mask = (1UL << 51) - 1;

    private static readonly Fe Zero = new(0, 0, 0, 0, 0);
    private static readonly Fe One = new(1, 0, 0, 0, 0);
    private static readonly Fe D = Decode(Convert.FromHexString("a3785913ca4deb75abd841414d0a700098e879777940c78c73fe6f2bee6c0352"));
    private static readonly Fe D2 = Add(D, D);
    private static readonly Fe SqrtMinusOne = Decode(Convert.FromHexString("b0a00e4a271beec478e42fad0618432fa7d7fb3d99004d2b0bdfc14f8024832b"));
    private static readonly Point Identity = new(Zero, One, One, Zero);
    private static readonly Point Base = DecodePoint(Convert.FromHexString("5866666666666666666666666666666666666666666666666666666666666666"))!.Value;
    private static readonly BigInteger Order = BigInteger.Pow(2, 252) + BigInteger.Parse("27742317777372353535851937790883648493", System.Globalization.CultureInfo.InvariantCulture);
    private static readonly byte[] OrderBytes = Order.ToByteArray(isUnsigned: true, isBigEndian: false);

    /// <summary>Whether <paramref name="signature"/> is <paramref name="publicKey"/>'s over the concatenation of <paramref name="message"/>.</summary>
    public static bool Verify(ReadOnlySpan<byte> publicKey, ReadOnlySpan<byte> signature, ReadOnlySpan<ReadOnlyMemory<byte>> message)
    {
        if (publicKey.Length != KeyBytes || signature.Length != SignatureBytes || DecodePoint(publicKey) is not { } a)
        {
            return false;
        }
        // A key of small order verifies a forged signature for every message.
        if (SmallOrder(a))
        {
            return false;
        }
        var r = signature[..32];
        var s = signature[32..];
        if (!BelowOrder(s) || DecodePoint(r) is not { } rPoint || SmallOrder(rPoint))
        {
            return false;
        }
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA512);
        sha.AppendData(r);
        sha.AppendData(publicKey);
        foreach (var part in message)
        {
            sha.AppendData(part.Span);
        }
        Span<byte> k = stackalloc byte[32];
        // Written in as few bytes as it takes, and Twin reads all 32.
        k.Clear();
        (new BigInteger(sha.GetHashAndReset(), isUnsigned: true, isBigEndian: false) % Order).TryWriteBytes(k, out _, isUnsigned: true, isBigEndian: false);
        // [S]B - [k]A = R, the cofactorless equation.
        return Same(Twin(s, Base, k, Negate(a)), rPoint);
    }

    private static bool SmallOrder(in Point p)
    {
        var p8 = Add(p, p);
        p8 = Add(p8, p8);
        p8 = Add(p8, p8);
        return Same(p8, Identity);
    }

    private static bool BelowOrder(ReadOnlySpan<byte> s)
    {
        for (var i = 31; i >= 0; i--)
        {
            if (s[i] != OrderBytes[i])
            {
                return s[i] < OrderBytes[i];
            }
        }
        return false;
    }

    // RFC 8032 §5.1.3: null for y not below p, a y off the curve, or x = 0 with its sign set.
    private static Point? DecodePoint(ReadOnlySpan<byte> encoded)
    {
        var y = Decode(encoded);
        Span<byte> canonical = stackalloc byte[32];
        Encode(y, canonical);
        canonical[31] |= (byte)(encoded[31] & 0x80);
        if (!canonical.SequenceEqual(encoded))
        {
            return null;
        }
        var sign = (encoded[31] & 0x80) != 0;
        var y2 = Square(y);
        var u = Sub(y2, One);
        var v = Add(Mul(D, y2), One);
        var v3 = Mul(Square(v), v);
        var x = Mul(Mul(u, v3), Pow22523(Mul(u, Mul(Square(v3), v))));
        var vx2 = Mul(v, Square(x));
        if (!Same(vx2, u))
        {
            if (!IsZero(Add(vx2, u)))
            {
                return null;
            }
            x = Mul(x, SqrtMinusOne);
        }
        if (sign && IsZero(x))
        {
            return null;
        }
        if (IsOdd(x) != sign)
        {
            x = Sub(Zero, x);
        }
        return new Point(x, y, One, Mul(x, y));
    }

    // [a]P + [b]Q over one chain of doublings.
    private static Point Twin(ReadOnlySpan<byte> a, in Point p, ReadOnlySpan<byte> b, in Point q)
    {
        var pq = Add(p, q);
        var r = Identity;
        for (var i = 255; i >= 0; i--)
        {
            r = Add(r, r);
            var bitA = (a[i / 8] >> (i % 8)) & 1;
            var bitB = (b[i / 8] >> (i % 8)) & 1;
            if (bitA == 1 && bitB == 1)
            {
                r = Add(r, pq);
            }
            else if (bitA == 1)
            {
                r = Add(r, p);
            }
            else if (bitB == 1)
            {
                r = Add(r, q);
            }
        }
        return r;
    }

    // RFC 8032 §5.1.4's addition, complete on the curve, so it doubles too.
    private static Point Add(in Point p, in Point q)
    {
        var a = Mul(Sub(p.Y, p.X), Sub(q.Y, q.X));
        var b = Mul(Add(p.Y, p.X), Add(q.Y, q.X));
        var c = Mul(Mul(p.T, D2), q.T);
        var d = Mul(Add(p.Z, p.Z), q.Z);
        var (e, f, g, h) = (Sub(b, a), Sub(d, c), Add(d, c), Add(b, a));
        return new Point(Mul(e, f), Mul(g, h), Mul(f, g), Mul(e, h));
    }

    private static Point Negate(in Point p) => new(Sub(Zero, p.X), p.Y, p.Z, Sub(Zero, p.T));

    private static bool Same(in Point p, in Point q) => Same(Mul(p.X, q.Z), Mul(q.X, p.Z)) && Same(Mul(p.Y, q.Z), Mul(q.Y, p.Z));

    // A Mul's, Sub's or Decode's limbs are below 2^52, an Add of two of them below 2^53: Sub's b is never an Add's, and Mul's
    // products of limbs below 2^53 fit UInt128 with their folds.
    private static Fe Add(in Fe a, in Fe b) => new(a.L0 + b.L0, a.L1 + b.L1, a.L2 + b.L2, a.L3 + b.L3, a.L4 + b.L4);

    // a + 4p - b: no limb goes below zero for b's limbs below 2^52.
    private static Fe Sub(in Fe a, in Fe b) => Carry(
        a.L0 + 0x1FFFFFFFFFFFB4 - b.L0, a.L1 + 0x1FFFFFFFFFFFFC - b.L1, a.L2 + 0x1FFFFFFFFFFFFC - b.L2,
        a.L3 + 0x1FFFFFFFFFFFFC - b.L3, a.L4 + 0x1FFFFFFFFFFFFC - b.L4);

    private static Fe Carry(ulong l0, ulong l1, ulong l2, ulong l3, ulong l4)
    {
        l1 += l0 >> 51;
        l0 &= Mask;
        l2 += l1 >> 51;
        l1 &= Mask;
        l3 += l2 >> 51;
        l2 &= Mask;
        l4 += l3 >> 51;
        l3 &= Mask;
        l0 += (l4 >> 51) * 19;
        l4 &= Mask;
        l1 += l0 >> 51;
        l0 &= Mask;
        return new Fe(l0, l1, l2, l3, l4);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static UInt128 M(ulong a, ulong b) => (UInt128)a * b;

    // 2^255 = 19 (mod p): each product past the fifth limb folds back times 19.
    private static Fe Mul(in Fe a, in Fe b)
    {
        ulong b1 = b.L1 * 19, b2 = b.L2 * 19, b3 = b.L3 * 19, b4 = b.L4 * 19;
        var r0 = M(a.L0, b.L0) + M(a.L1, b4) + M(a.L2, b3) + M(a.L3, b2) + M(a.L4, b1);
        var r1 = M(a.L0, b.L1) + M(a.L1, b.L0) + M(a.L2, b4) + M(a.L3, b3) + M(a.L4, b2);
        var r2 = M(a.L0, b.L2) + M(a.L1, b.L1) + M(a.L2, b.L0) + M(a.L3, b4) + M(a.L4, b3);
        var r3 = M(a.L0, b.L3) + M(a.L1, b.L2) + M(a.L2, b.L1) + M(a.L3, b.L0) + M(a.L4, b4);
        var r4 = M(a.L0, b.L4) + M(a.L1, b.L3) + M(a.L2, b.L2) + M(a.L3, b.L1) + M(a.L4, b.L0);
        r1 += r0 >> 51;
        r2 += r1 >> 51;
        r3 += r2 >> 51;
        r4 += r3 >> 51;
        var l0 = (UInt128)((ulong)r0 & Mask) + ((r4 >> 51) * 19);
        var l1 = ((ulong)r1 & Mask) + (ulong)(l0 >> 51);
        return new Fe((ulong)l0 & Mask, l1, (ulong)r2 & Mask, (ulong)r3 & Mask, (ulong)r4 & Mask);
    }

    private static Fe Square(in Fe a) => Mul(a, a);

    // a^(2^252 - 3), that is (p - 5) / 8: every bit set below 252 but bit 1.
    private static Fe Pow22523(in Fe a)
    {
        var r = One;
        for (var i = 251; i >= 0; i--)
        {
            r = Square(r);
            if (i != 1)
            {
                r = Mul(r, a);
            }
        }
        return r;
    }

    // The value below p: f + 19 reaches 2^255 exactly when f is p or more.
    private static Fe Reduce(in Fe a)
    {
        var f = Carry(a.L0, a.L1, a.L2, a.L3, a.L4);
        f = Carry(f.L0, f.L1, f.L2, f.L3, f.L4);
        var q = (f.L0 + 19) >> 51;
        q = (f.L1 + q) >> 51;
        q = (f.L2 + q) >> 51;
        q = (f.L3 + q) >> 51;
        q = (f.L4 + q) >> 51;
        ulong l0 = f.L0 + (19 * q), l1 = f.L1, l2 = f.L2, l3 = f.L3, l4 = f.L4;
        l1 += l0 >> 51;
        l0 &= Mask;
        l2 += l1 >> 51;
        l1 &= Mask;
        l3 += l2 >> 51;
        l2 &= Mask;
        l4 += l3 >> 51;
        l3 &= Mask;
        l4 &= Mask;
        return new Fe(l0, l1, l2, l3, l4);
    }

    private static void Encode(in Fe a, Span<byte> into)
    {
        var f = Reduce(a);
        var lo = f.L0 | ((UInt128)f.L1 << 51) | ((UInt128)f.L2 << 102);
        var hi = (f.L2 >> 26) | ((UInt128)f.L3 << 25) | ((UInt128)f.L4 << 76);
        for (var i = 0; i < 16; i++)
        {
            into[i] = (byte)(lo >> (8 * i));
            into[16 + i] = (byte)(hi >> (8 * i));
        }
    }

    // Bit 255 is left out: where a point is encoded, it's the sign of x.
    private static Fe Decode(ReadOnlySpan<byte> encoded)
    {
        UInt128 lo = 0, hi = 0;
        for (var i = 15; i >= 0; i--)
        {
            lo = (lo << 8) | encoded[i];
            hi = (hi << 8) | encoded[16 + i];
        }
        return new Fe((ulong)lo & Mask, (ulong)(lo >> 51) & Mask, (ulong)((lo >> 102) | (hi << 26)) & Mask,
            (ulong)(hi >> 25) & Mask, (ulong)(hi >> 76) & Mask);
    }

    private static bool IsZero(in Fe a)
    {
        var f = Reduce(a);
        return (f.L0 | f.L1 | f.L2 | f.L3 | f.L4) == 0;
    }

    private static bool Same(in Fe a, in Fe b) => IsZero(Sub(a, b));

    private static bool IsOdd(in Fe a) => (Reduce(a).L0 & 1) == 1;

    private readonly struct Fe(ulong l0, ulong l1, ulong l2, ulong l3, ulong l4)
    {
        public readonly ulong L0 = l0, L1 = l1, L2 = l2, L3 = l3, L4 = l4;
    }

    // Extended coordinates: x = X/Z, y = Y/Z, xy = T/Z.
    private readonly record struct Point(Fe X, Fe Y, Fe Z, Fe T);
}
