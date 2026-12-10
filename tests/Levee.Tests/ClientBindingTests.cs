namespace Levee.Tests;

/// <summary>A registered client's row is bound to a scope key or a parent, taken as the one it is where the store reads it.</summary>
public sealed class ClientBindingTests
{
    [Fact]
    public void A_row_is_bound_to_its_scope_key_or_its_parent()
    {
        Assert.Equal("scope:acme:live", ClientBinding.Of("acme:live", null).Match(s => $"scope:{s}", p => $"parent:{p}"));
        Assert.Equal("parent:acme", ClientBinding.Of(null, "acme").Match(s => $"scope:{s}", p => $"parent:{p}"));
    }

    [Theory]
    [InlineData("acme:live", "acme")]
    [InlineData(null, null)]
    [InlineData("", null)]
    [InlineData(null, "")]
    public void A_row_bound_to_both_or_neither_is_refused_where_its_read(string? scopeKey, string? parent) =>
        Assert.Throws<InvalidOperationException>(() => ClientBinding.Of(scopeKey, parent));
}
