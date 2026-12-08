using System.Numerics;
using System.Text.Json;

namespace Levee.Tests;

/// <summary>
/// Ed25519 verification held to what others publish: RFC 8032's own vectors and Wycheproof's corpus of edge cases, and the
/// strictness libsodium verifies with.
/// </summary>
public sealed class Ed25519Tests
{
    private static readonly BigInteger Order = BigInteger.Pow(2, 252) + BigInteger.Parse("27742317777372353535851937790883648493", System.Globalization.CultureInfo.InvariantCulture);

    // RFC 8032 §7.1: TEST 1, 2, 3 and SHA(abc).
    [Theory]
    [InlineData("d75a980182b10ab7d54bfed3c964073a0ee172f3daa62325af021a68f707511a", "",
        "e5564300c360ac729086e2cc806e828a84877f1eb8e5d974d873e065224901555fb8821590a33bacc61e39701cf9b46bd25bf5f0595bbe24655141438e7a100b")]
    [InlineData("3d4017c3e843895a92b70aa74d1b7ebc9c982ccf2ec4968cc0cd55f12af4660c", "72",
        "92a009a9f0d4cab8720e820b5f642540a2b27b5416503f8fb3762223ebdb69da085ac1e43e15996e458f3613d0f11d8c387b2eaeb4302aeeb00d291612bb0c00")]
    [InlineData("fc51cd8e6218a1a38da47ed00230f0580816ed13ba3303ac5deb911548908025", "af82",
        "6291d657deec24024827e69c3abe01a30ce548a284743a445e3680d7db5ac3ac18ff9b538d16f290ae67f760984dc6594a7c15e9716ed28dc027beceea1ec40a")]
    [InlineData("ec172b93ad5e563bf4932c70e1245034c35467ef2efd4d64ebf819683467e2bf",
        "ddaf35a193617abacc417349ae20413112e6fa4e89a97ea20a9eeee64b55d39a2192992a274fc1a836ba3c23a3feebbd454d4423643ce80e2a9ac94fa54ca49f",
        "dc2a4459e7369633a52b1bf277839a00201009a3efbf3ecb69bea2186c26b58909351fc9ac90b3ecfdfbc7c66431e0303dca179c138ac17ad9bef1177331a704")]
    public void The_rfcs_vectors_verify_and_a_flipped_bit_anywhere_doesnt(string key, string message, string signature)
    {
        var (k, m, s) = (Convert.FromHexString(key), Convert.FromHexString(message), Convert.FromHexString(signature));
        Assert.True(InboundSignatures.Ed25519(k, s, m));
        for (var bit = 0; bit < s.Length * 8; bit += 7)
        {
            Assert.False(InboundSignatures.Ed25519(k, Flipped(s, bit), m));
        }
        Assert.False(InboundSignatures.Ed25519(Flipped(k, 3), s, m));
        Assert.False(InboundSignatures.Ed25519(k, s, (byte[])[.. m, 0]));
    }

    [Fact]
    public void Wycheproofs_corpus_is_answered_as_it_says()
    {
        using var corpus = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Vectors", "wycheproof-ed25519.json")));
        var wrong = new List<string>();
        var count = 0;
        foreach (var group in corpus.RootElement.GetProperty("testGroups").EnumerateArray())
        {
            var key = Convert.FromHexString(group.GetProperty("publicKey").GetProperty("pk").GetString()!);
            foreach (var test in group.GetProperty("tests").EnumerateArray())
            {
                count++;
                var verified = InboundSignatures.Ed25519(key, Convert.FromHexString(test.GetProperty("sig").GetString()!), Convert.FromHexString(test.GetProperty("msg").GetString()!));
                // Where Wycheproof leaves it to the verifier, Levee's is libsodium's: a key of small order is refused, a key of
                // mixed order taken, its signature held to the cofactorless equation.
                var flags = test.GetProperty("flags").EnumerateArray().Select(f => f.GetString()).ToList();
                var expected = test.GetProperty("result").GetString() switch
                {
                    "valid" => true,
                    "invalid" => false,
                    _ when flags.Contains("SmallOrderPublicKey") => false,
                    _ when flags.Contains("MixedOrderPublicKey") => true,
                    var result => throw new InvalidOperationException($"tcId {test.GetProperty("tcId")}: no expectation for {result} {string.Join(',', flags)}"),
                };
                if (verified != expected)
                {
                    wrong.Add($"tcId {test.GetProperty("tcId")}: {test.GetProperty("comment")}");
                }
            }
        }
        Assert.Equal(210, count);
        Assert.Empty(wrong);
    }

    [Fact]
    public void A_message_is_its_parts_in_order_wherever_they_split()
    {
        var key = Convert.FromHexString("fc51cd8e6218a1a38da47ed00230f0580816ed13ba3303ac5deb911548908025");
        var signature = Convert.FromHexString("6291d657deec24024827e69c3abe01a30ce548a284743a445e3680d7db5ac3ac18ff9b538d16f290ae67f760984dc6594a7c15e9716ed28dc027beceea1ec40a");
        byte[] af = [0xaf], x82 = [0x82], both = [0xaf, 0x82], none = [];

        Assert.True(InboundSignatures.Ed25519(key, signature, af, x82));
        Assert.True(InboundSignatures.Ed25519(key, signature, none, both));
        Assert.True(InboundSignatures.Ed25519(key, signature, both, none));
        Assert.True(InboundSignatures.Ed25519(key, signature, af, none, x82));
        Assert.False(InboundSignatures.Ed25519(key, signature, x82, af));
    }

    [Fact]
    public void A_signature_whose_s_isnt_below_the_order_doesnt_verify()
    {
        var key = Convert.FromHexString("d75a980182b10ab7d54bfed3c964073a0ee172f3daa62325af021a68f707511a");
        var signature = Convert.FromHexString("e5564300c360ac729086e2cc806e828a84877f1eb8e5d974d873e065224901555fb8821590a33bacc61e39701cf9b46bd25bf5f0595bbe24655141438e7a100b");
        var s = new BigInteger(signature.AsSpan(32), isUnsigned: true);

        // S + L is the same scalar, so only the order's bound refuses it.
        Assert.False(InboundSignatures.Ed25519(key, [.. signature[..32], .. Scalar(s + Order)], []));
        Assert.False(InboundSignatures.Ed25519(key, [.. signature[..32], .. Scalar(Order)], []));
    }

    [Theory]
    // The identity, of small order: it would verify a forgery for every message.
    [InlineData("0100000000000000000000000000000000000000000000000000000000000000")]
    // y = p, not canonical.
    [InlineData("edffffffffffffffffffffffffffffffffffffffffffffffffffffffffffff7f")]
    // y = 1, x = 0, with x's sign set.
    [InlineData("0100000000000000000000000000000000000000000000000000000000000080")]
    // y = 2: no x on the curve.
    [InlineData("0200000000000000000000000000000000000000000000000000000000000000")]
    public void A_key_that_isnt_a_canonical_point_of_more_than_small_order_verifies_nothing(string key)
    {
        var forged = new byte[64];
        Convert.FromHexString("0100000000000000000000000000000000000000000000000000000000000000").CopyTo(forged, 0);
        Assert.False(InboundSignatures.Ed25519(Convert.FromHexString(key), forged, []));
    }

    [Fact]
    public void A_key_or_signature_of_the_wrong_length_is_no_match()
    {
        var key = Convert.FromHexString("d75a980182b10ab7d54bfed3c964073a0ee172f3daa62325af021a68f707511a");
        var signature = Convert.FromHexString("e5564300c360ac729086e2cc806e828a84877f1eb8e5d974d873e065224901555fb8821590a33bacc61e39701cf9b46bd25bf5f0595bbe24655141438e7a100b");

        Assert.False(InboundSignatures.Ed25519(key.AsSpan(..31), signature, []));
        Assert.False(InboundSignatures.Ed25519([.. key, 0], signature, []));
        Assert.False(InboundSignatures.Ed25519(key, signature.AsSpan(..63), []));
        Assert.False(InboundSignatures.Ed25519(key, [.. signature, 0], []));
    }

    private static byte[] Flipped(byte[] bytes, int bit)
    {
        var flipped = (byte[])bytes.Clone();
        flipped[bit / 8] ^= (byte)(1 << (bit % 8));
        return flipped;
    }

    private static byte[] Scalar(BigInteger value)
    {
        var bytes = new byte[32];
        value.TryWriteBytes(bytes, out _, isUnsigned: true);
        return bytes;
    }
}
