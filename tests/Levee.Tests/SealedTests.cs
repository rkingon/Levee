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

    // Its signature names no seal, so the build can't judge it where it's called: the seal itself refuses the record.
    private static void SealedAnyhow<T>(T credential)
        where T : class => _ = Sealed.Of(credential);
}

[Credential]
public sealed partial record PrintedKey(string Account, [property: Secret] string Key);

public sealed record UnmarkedKey(string Account, string Key);
