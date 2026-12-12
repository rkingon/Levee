namespace Levee.Tests;

/// <summary>A credential sealed only as a record Levee printed, and bound to a slot no other slot's parts can spell.</summary>
public sealed class SealedTests
{
    [Fact]
    public void A_schema_and_a_table_are_each_their_own_part_of_what_a_credential_is_bound_to()
    {
        var key = Guid.CreateVersion7();

        var dotted = new SealedSlot("app", "a.b", "c", "key", key);
        var other = new SealedSlot("app", "a", "b.c", "key", key);

        Assert.NotEqual(dotted.Purposes, other.Purposes);
    }

    [Fact]
    public void A_credential_record_Levee_printed_is_sealed_and_one_it_didnt_is_refused()
    {
        Assert.NotNull(Sealed.Of(new PrintedKey("acct", "secret")));

        var refused = Assert.Throws<InvalidOperationException>(() => SealedAnyhow(new UnmarkedKey("acct", "secret")));

        Assert.Contains("isn't a [Credential] record whose printing Levee's generator wrote", refused.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// A credential is the platform's only where every key it opens was loaded from a row of a table only the platform writes:
    /// one made from text, one not yet saved, and a rotation with one tenant's slot beside the platform's are none.
    /// </summary>
    [Fact]
    public void A_credential_is_the_platforms_only_where_every_key_it_opens_is_on_a_table_only_the_platform_writes()
    {
        static Sealed<PrintedKey> Loaded(bool platform) =>
            (Sealed<PrintedKey>)((ISealed)Sealed<PrintedKey>.Read([1])).Bind([1], new SealedSlot("app", "public", "keys", "key", Guid.CreateVersion7()), null,
                typeof(object), null, platform, withheld: false);

        Assert.True(Http.ProviderCredential.Bearer(Loaded(platform: true), k => k.Key).Platform);
        Assert.True(Http.ProviderCredential.Signed([Loaded(platform: true), Loaded(platform: true)], k => k.Key).Platform);
        Assert.False(Http.ProviderCredential.Bearer(Loaded(platform: false), k => k.Key).Platform);
        Assert.False(Http.ProviderCredential.Signed([Loaded(platform: true), Loaded(platform: false)], k => k.Key).Platform);
        Assert.False(Http.ProviderCredential.Signed<PrintedKey>([null], k => k.Key).Platform);
        Assert.False(Http.ProviderCredential.Bearer(Sealed.Of(new PrintedKey("acct", "secret")), k => k.Key).Platform);
        Assert.False(Http.ProviderCredential.Bearer("conn", "token").Platform);
    }

    // Its signature names no seal, so the build can't judge it where it's called: the seal itself refuses the record.
    private static void SealedAnyhow<T>(T credential)
        where T : class => _ = Sealed.Of(credential);
}

[Credential]
public sealed partial record PrintedKey(string Account, [property: Secret] string Key);

public sealed record UnmarkedKey(string Account, string Key);
