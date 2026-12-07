namespace Levee.Tests;

/// <summary>What the catalog refuses of a <see cref="QuotaAttribute"/>, as a Host starts.</summary>
public sealed class QuotaCatalogTests
{
    private static OperationDescriptor Counted(string name, QuotaAttribute quota, Effects effects = Effects.Write, bool platform = false) =>
        Counted<Board>(name, quota, effects, platform);

    private static OperationDescriptor Counted<TOperation>(string name, QuotaAttribute quota, Effects effects = Effects.Write, bool platform = false)
        where TOperation : class, IOperation<BoardView> =>
        OperationDescriptor.Create<TOperation, BoardView>(name, "", "member", effects, effects == Effects.Read ? Idempotency.Safe : Idempotency.Idempotent, platform,
            metadata: [quota]);

    [Theory]
    [InlineData("Lookups", 10, 60, "its name 'Lookups' isn't lowercase and dotted")]
    [InlineData("lookups", 0, 60, "its Limit is 0, and a quota allows at least one call")]
    [InlineData("lookups", 10, 0, "its WindowSeconds is 0, outside 1 to 2678400 (31 days)")]
    [InlineData("lookups", 10, 2678401, "its WindowSeconds is 2678401, outside 1 to 2678400 (31 days)")]
    public void A_quota_that_cant_be_counted_as_declared_is_refused(string quota, int limit, int window, string why)
    {
        var refused = Assert.Throws<InvalidOperationException>(() => new OperationCatalog([Counted("probe.counted",
            new QuotaAttribute(quota) { Limit = limit, WindowSeconds = window })]));

        Assert.StartsWith($"probe.counted is counted against the quota {quota}, but {why}. Fix: ", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_quota_by_scope_where_there_is_none_or_uncounted_on_a_write_is_refused()
    {
        var platform = Assert.Throws<InvalidOperationException>(() => new OperationCatalog([Counted("probe.counted",
            new QuotaAttribute("lookups") { By = QuotaBy.Scope, Limit = 1, WindowSeconds = 60 }, platform: true)]));
        var uncounted = Assert.Throws<InvalidOperationException>(() => new OperationCatalog([Counted("probe.counted",
            new QuotaAttribute("lookups") { Limit = 1, WindowSeconds = 60, WhenUncounted = Uncounted.Allow })]));

        Assert.Contains("it counts by scope, and it runs in no partition's", platform.Message, StringComparison.Ordinal);
        Assert.Contains("a write's count is taken in its own transaction", uncounted.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void One_quota_declared_two_ways_is_refused_and_declared_alike_is_shared()
    {
        var refused = Assert.Throws<InvalidOperationException>(() => new OperationCatalog([
            Counted("probe.a", new QuotaAttribute("invitations") { Limit = 10, WindowSeconds = 86400 }),
            Counted<SharedBoard>("probe.b", new QuotaAttribute("invitations") { Limit = 20, WindowSeconds = 86400 }),
        ]));
        var shared = new OperationCatalog([
            Counted("probe.a", new QuotaAttribute("invitations") { Limit = 10, WindowSeconds = 86400 }),
            Counted<SharedBoard>("probe.b", new QuotaAttribute("invitations") { Limit = 10, WindowSeconds = 86400 }),
        ]);
        var read = new OperationCatalog([
            Counted("probe.c", new QuotaAttribute("lookups") { Limit = 100, WindowSeconds = 3600, WhenUncounted = Uncounted.Allow }, Effects.Read),
        ]);

        Assert.StartsWith("The quota invitations is declared differently by the operations that share it (probe.a: By = QuotaBy.Subject, Limit = 10, "
            + "WindowSeconds = 86400; probe.b: By = QuotaBy.Subject, Limit = 20, WindowSeconds = 86400)", refused.Message, StringComparison.Ordinal);
        Assert.Equal((2, 1), (shared.All.Count, read.All.Count));
    }
}

