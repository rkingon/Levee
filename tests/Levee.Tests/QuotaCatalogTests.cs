namespace Levee.Tests;

/// <summary>What the catalog refuses of a <see cref="QuotaAttribute"/>, as a Host starts.</summary>
public sealed class QuotaCatalogTests
{
    private static OperationDescriptor Counted(string name, QuotaAttribute quota, Effects effects = Effects.Write, bool platform = false) =>
        Counted<Board>(name, quota, effects, platform);

    private static OperationDescriptor Counted<TOperation>(string name, QuotaAttribute quota, Effects effects = Effects.Write, bool platform = false,
        ScopeLevel level = ScopeLevel.Partition)
        where TOperation : class, IOperation<BoardView> =>
        OperationDescriptor.Create<TOperation, BoardView>(name, "", "member", effects, effects == Effects.Read ? Idempotency.Safe : Idempotency.Idempotent, platform,
            metadata: [quota], level: level);

    private static QuotaAttribute ByMember(string member) => new("sign_ups") { By = QuotaBy.Member, Member = member, Limit = 3, WindowSeconds = 86400 };

    [Theory]
    [InlineData(nameof(SignUpBoard.Address), null)]
    [InlineData(nameof(SignUpBoard.Zip), null)]
    [InlineData(nameof(SignUpBoard.Id), null)]
    [InlineData(nameof(SignUpBoard.Seat), null)]
    [InlineData(nameof(SignUpBoard.Nickname), "its Member Nickname is nullable, and a value that isn't sent has nothing to count by")]
    [InlineData(nameof(SignUpBoard.Near), "its Member Near is nullable, and a value that isn't sent has nothing to count by")]
    [InlineData(nameof(SignUpBoard.Score), "its Member Score is a Decimal, and only a string, Guid, int or long, or a value object written as one, is one value however it's sent")]
    [InlineData("Missing", "its Member Missing is no property of SignUpBoard its wire carries")]
    public void A_quota_by_member_counts_only_a_scalar_that_is_always_sent(string member, string? why)
    {
        var build = () => new OperationCatalog([Counted<SignUpBoard>("probe.sign_up", ByMember(member))]);

        if (why is null)
        {
            Assert.Single(build().All);
            return;
        }
        Assert.StartsWith($"probe.sign_up is counted against the quota sign_ups, but {why}. Fix: ", Assert.Throws<InvalidOperationException>(build).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_member_named_without_counting_by_it_or_counting_by_none_or_at_a_parents_level_is_refused()
    {
        var unnamed = Assert.Throws<InvalidOperationException>(() => new OperationCatalog([Counted<SignUpBoard>("probe.sign_up",
            new QuotaAttribute("sign_ups") { By = QuotaBy.Member, Limit = 1, WindowSeconds = 60 })]));
        var stray = Assert.Throws<InvalidOperationException>(() => new OperationCatalog([Counted<SignUpBoard>("probe.sign_up",
            new QuotaAttribute("sign_ups") { Member = nameof(SignUpBoard.Address), Limit = 1, WindowSeconds = 60 })]));
        var parent = Assert.Throws<InvalidOperationException>(() => new OperationCatalog([Counted<SignUpBoard>("probe.sign_up",
            ByMember(nameof(SignUpBoard.Address)), Effects.Read, level: ScopeLevel.Parent)]));

        Assert.Contains("it counts by a member and names none", unnamed.Message, StringComparison.Ordinal);
        Assert.Contains("it names Member = Address, which only By = QuotaBy.Member counts by", stray.Message, StringComparison.Ordinal);
        Assert.Contains("it counts by a member at its parent's level", parent.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void One_quota_by_member_is_shared_only_by_members_of_one_type_counted_in_a_scope_or_in_none_alike()
    {
        var shared = new OperationCatalog([
            Counted<SignUpBoard>("probe.a", ByMember(nameof(SignUpBoard.Address))),
            Counted<InviteBoard>("probe.b", ByMember(nameof(InviteBoard.Invitee))),
        ]);
        var types = Assert.Throws<InvalidOperationException>(() => new OperationCatalog([
            Counted<SignUpBoard>("probe.a", ByMember(nameof(SignUpBoard.Address))),
            Counted<InviteBoard>("probe.b", ByMember(nameof(InviteBoard.Seat))),
        ]));
        var scopes = Assert.Throws<InvalidOperationException>(() => new OperationCatalog([
            Counted<SignUpBoard>("probe.a", ByMember(nameof(SignUpBoard.Address))),
            Counted<InviteBoard>("probe.b", ByMember(nameof(InviteBoard.Invitee)), platform: true),
        ]));

        Assert.Equal(2, shared.All.Count);
        Assert.StartsWith("The quota sign_ups is declared differently by the operations that share it (probe.a: By = QuotaBy.Member, Member = Address "
            + "(String, in a scope), Limit = 3, WindowSeconds = 86400; probe.b: By = QuotaBy.Member, Member = Seat (Int32, in a scope)", types.Message, StringComparison.Ordinal);
        Assert.Contains("probe.b: By = QuotaBy.Member, Member = Invitee (String, platform)", scopes.Message, StringComparison.Ordinal);
    }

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
    public void A_quota_by_parent_is_counted_only_under_a_parent_and_one_by_the_platform_anywhere()
    {
        QuotaAttribute Across(QuotaBy by) => new("sends") { By = by, Limit = 1, WindowSeconds = 60 };
        OperationDescriptor Unscoped(QuotaBy by) => OperationDescriptor.Create<Board, BoardView>("probe.counted", "", "member", Effects.Write, Idempotency.Idempotent,
            platform: false, metadata: [Across(by)], unscoped: true);

        var platform = Assert.Throws<InvalidOperationException>(() => new OperationCatalog([Counted("probe.counted", Across(QuotaBy.Parent), platform: true)]));
        var unscoped = Assert.Throws<InvalidOperationException>(() => new OperationCatalog([Unscoped(QuotaBy.Parent)]));
        var held = new OperationCatalog([
            Counted("probe.a", Across(QuotaBy.Parent)),
            Counted<SharedBoard>("probe.b", Across(QuotaBy.Parent), Effects.Read, level: ScopeLevel.Parent),
        ]);
        var everywhere = new OperationCatalog([
            Counted("probe.a", Across(QuotaBy.Platform)),
            Counted<SharedBoard>("probe.b", Across(QuotaBy.Platform), platform: true),
            Counted<SignUpBoard>("probe.c", Across(QuotaBy.Platform), Effects.Read, level: ScopeLevel.Parent),
        ]);
        var unscopedPlatform = new OperationCatalog([Unscoped(QuotaBy.Platform)]);

        Assert.Contains("it counts by its parent, and it runs under none", platform.Message, StringComparison.Ordinal);
        Assert.Contains("it counts by its parent, and it runs under none", unscoped.Message, StringComparison.Ordinal);
        Assert.Equal((2, 3, 1), (held.All.Count, everywhere.All.Count, unscopedPlatform.All.Count));
    }

    [Fact]
    public void One_quota_counted_by_its_parent_and_by_scope_is_declared_two_ways()
    {
        var refused = Assert.Throws<InvalidOperationException>(() => new OperationCatalog([
            Counted("probe.a", new QuotaAttribute("sends") { By = QuotaBy.Parent, Limit = 10, WindowSeconds = 60 }),
            Counted<SharedBoard>("probe.b", new QuotaAttribute("sends") { By = QuotaBy.Scope, Limit = 10, WindowSeconds = 60 }),
        ]));

        Assert.Contains("probe.a: By = QuotaBy.Parent, Limit = 10, WindowSeconds = 60; probe.b: By = QuotaBy.Scope", refused.Message, StringComparison.Ordinal);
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

[Operation("probe.sign_up_board", "member", CallerScoped = true)]
public sealed record SignUpBoard(string Address, Zip Zip, Guid Id, long Seat, string? Nickname, int? Near, decimal Score) : IOperation<BoardView>;

[Operation("probe.invite_board", "member", CallerScoped = true)]
public sealed record InviteBoard(string Invitee, int Seat) : IOperation<BoardView>;

internal sealed class SignUpBoardHandler : IOperationHandler<SignUpBoard, BoardView>
{
    public Task<Result<BoardView>> HandleAsync(SignUpBoard operation, OperationContext context, CancellationToken ct) =>
        Task.FromResult<Result<BoardView>>(new BoardView(operation.Address, 1, context.Principal.Subject));
}

internal sealed class InviteBoardHandler : IOperationHandler<InviteBoard, BoardView>
{
    public Task<Result<BoardView>> HandleAsync(InviteBoard operation, OperationContext context, CancellationToken ct) =>
        Task.FromResult<Result<BoardView>>(new BoardView(operation.Invitee, 1, context.Principal.Subject));
}
