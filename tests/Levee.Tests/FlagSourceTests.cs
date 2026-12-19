using Fixture = Levee.Fixtures.Flags;
using Microsoft.Extensions.DependencyInjection;

namespace Levee.Tests;

/// <summary>What the app's flag source was asked, and what it saw as it was asked.</summary>
internal sealed class FlagAsks
{
    public List<(string Flag, string Partition, string? CheckedFor, bool Checking, bool Handler)> Asked { get; } = [];

    /// <summary>The partitions each flag is on for; any other answers off, and a flag it doesn't name, null.</summary>
    public Dictionary<string, string[]> On { get; } = new(StringComparer.Ordinal) { ["reports.beta"] = ["acme"] };

    public bool Throws { get; set; }
}

/// <summary>The app's own flag service: on for the partitions it names, null for a flag it doesn't know.</summary>
internal sealed class RecordingFlagSource(FlagAsks asks) : IFlagSource
{
    public ValueTask<bool?> IsOnAsync(string flag, string partition, CancellationToken ct)
    {
        asks.Asked.Add((flag, partition, AmbientOperation.CheckedFor?.Descriptor.Name, AmbientOperation.Checking, AmbientOperation.Current is not null));
        if (asks.Throws)
        {
            throw new InvalidOperationException("The flag service's outage.");
        }
        return ValueTask.FromResult(asks.On.TryGetValue(flag, out var partitions) ? partitions.Contains(partition, StringComparer.Ordinal) : (bool?)null);
    }
}

/// <summary>
/// An app that answers its flags with its own source and composes no Levee.Plans: the source alone lets it start, gates its
/// operations by the call's partition, hides them from that partition's listing, and is what a handler reads.
/// </summary>
public sealed class FlagSourceTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static OperationDescriptor Of<TOperation, TResult>(string name, bool unscoped = false) where TOperation : class, IOperation<TResult> =>
        OperationDescriptor.Create<TOperation, TResult>(name, "", "member", Effects.Read, Idempotency.Safe, platform: false,
            metadata: [.. typeof(TOperation).GetCustomAttributes(inherit: false).OfType<Attribute>()], unscoped: unscoped);

    private static readonly OperationDescriptor[] Part =
    [
        Of<Fixture.Report, int>("flags.report"), Of<Fixture.Export, int>("flags.export"), Of<Fixture.Search, int>("flags.search"),
        Of<Fixture.ReadBeta, bool>("flags.read"),
    ];

    private static IServiceProvider Services(FlagAsks? asks, IEnumerable<OperationDescriptor>? part = null) =>
        DispatcherTests.Services(new Store(), new Outcomes(), more: s =>
        {
            // The gate arrives with the part alone: the test's own catalog has none.
            s.AddLeveePart(part ?? Part);
            s.AddSingleton<IAccessPolicy>(new ListsAllGrantsAll());
            s.AddScoped<Fixture.ReportHandler>()
                .AddScoped<IOperationHandler<Fixture.Report, int>>(p => p.GetRequiredService<Fixture.ReportHandler>())
                .AddScoped<IOperationHandler<Fixture.Export, int>>(p => p.GetRequiredService<Fixture.ReportHandler>())
                .AddScoped<IOperationHandler<Fixture.Search, int>>(p => p.GetRequiredService<Fixture.ReportHandler>())
                .AddScoped<IOperationHandler<Fixture.ReadBeta, bool>, Fixture.ReadBetaHandler>();
            if (asks is not null)
            {
                // Registered after the composition, as an app's Composition does: scoped, never made from the root.
                s.AddSingleton(asks).AddScoped<IFlagSource, RecordingFlagSource>();
            }
        });

    private static Dispatcher Dispatcher(FlagAsks? asks) => Services(asks).GetRequiredService<Dispatcher>();

    private static async Task<IReadOnlyList<string>> ListedAsync(Dispatcher dispatcher, Principal caller) =>
        [.. (await dispatcher.ListedAsync(caller, Part, Ct)).Value.Select(o => o.Name)];

    [Fact]
    public async Task Without_a_source_or_Levee_Plans_a_gate_refuses_the_start_and_with_a_source_alone_it_starts()
    {
        var refused = Assert.Throws<InvalidOperationException>(() => Dispatcher(asks: null));
        var atStart = await new FlagsAtStart().ProblemsAsync(Services(asks: null), Ct);

        Assert.Contains("flags.report declares [Gated(typeof(BetaReports))], and the app doesn't compose Levee.Plans nor register an IFlagSource", refused.Message, StringComparison.Ordinal);
        Assert.Contains("services.AddScoped<IFlagSource, <YourFlagSource>>()", refused.Message, StringComparison.Ordinal);
        Assert.Contains(atStart, p => p.StartsWith("flags.report declares [Gated(typeof(BetaReports))]", StringComparison.Ordinal));
        Assert.NotNull(Dispatcher(new FlagAsks()));
        Assert.Empty(await new FlagsAtStart().ProblemsAsync(Services(new FlagAsks()), Ct));
    }

    [Fact]
    public async Task A_gated_call_is_admitted_or_refused_by_the_source_for_its_partition_and_a_flag_it_leaves_is_off()
    {
        var asks = new FlagAsks();
        var dispatcher = Dispatcher(asks);

        var admitted = await dispatcher.SendAsync(new Fixture.Report("acme:test"), new Granted("ada"), Ct);
        var elsewhere = await dispatcher.SendAsync(new Fixture.Report("globex"), new Granted("ada"), Ct);
        var unknown = await dispatcher.SendAsync(new Fixture.Search("acme"), new Granted("ada"), Ct);

        Assert.Equal(1, admitted.Value);
        Assert.Equal(LeveeErrors.FlagOff, elsewhere.Error?.Code);
        Assert.Equal(LeveeErrors.FlagOff, unknown.Error?.Code);
        Assert.Equal([("reports.beta", "acme"), ("reports.beta", "globex"), ("search.beta", "acme")], asks.Asked.Select(a => (a.Flag, a.Partition)));
        Assert.All(asks.Asked, a => Assert.True(a.Checking && !a.Handler));
    }

    [Fact]
    public async Task A_partitions_listing_asks_each_flag_once_and_hides_what_its_off_for_and_an_unscoped_listing_asks_nothing()
    {
        var asks = new FlagAsks();
        var dispatcher = Dispatcher(asks);

        var acme = await ListedAsync(dispatcher, new ScopedGranted("key", "acme:test"));
        Assert.Equal([("reports.beta", "acme"), ("search.beta", "acme")], asks.Asked.Select(a => (a.Flag, a.Partition)));
        Assert.All(asks.Asked, a => Assert.True(a.Checking && a.CheckedFor is null));
        asks.Asked.Clear();
        var globex = await ListedAsync(dispatcher, new ScopedGranted("key", "globex"));
        asks.Asked.Clear();
        var unscoped = await ListedAsync(dispatcher, new Granted("ada"));

        Assert.Equal(["flags.report", "flags.export", "flags.read"], acme);
        Assert.Equal(["flags.read"], globex);
        Assert.Equal(Part.Select(o => o.Name), unscoped);
        Assert.Empty(asks.Asked);
    }

    [Fact]
    public async Task A_handler_reads_the_source_for_its_partition_asked_as_a_check_of_its_own_call()
    {
        var asks = new FlagAsks();
        var dispatcher = Dispatcher(asks);

        var on = await dispatcher.SendAsync(new Fixture.ReadBeta("acme:test"), new Granted("ada"), Ct);
        var off = await dispatcher.SendAsync(new Fixture.ReadBeta("globex"), new Granted("ada"), Ct);

        Assert.True(on.Value);
        Assert.False(off.Value);
        Assert.Equal([("reports.beta", "acme", "flags.read", true, false), ("reports.beta", "globex", "flags.read", true, false)], asks.Asked);
    }

    [Fact]
    public async Task A_source_that_throws_fails_the_call_and_the_listing_never_opens_them()
    {
        var dispatcher = Dispatcher(new FlagAsks { Throws = true });

        var sent = await dispatcher.SendAsync(new Fixture.Report("acme"), new Granted("ada"), Ct);
        var listed = await dispatcher.ListedAsync(new ScopedGranted("key", "acme"), Part, Ct);

        Assert.Equal(LeveeErrors.Internal, sent.Error?.Code);
        Assert.Equal(LeveeErrors.Internal, listed.Error?.Code);
    }

    [Fact]
    public void Where_the_source_answers_without_Levee_Plans_a_gate_outside_a_partition_still_refuses_the_start()
    {
        var refused = Assert.Throws<InvalidOperationException>(() =>
            Services(new FlagAsks(), [.. Part, Of<Fixture.Everywhere, int>("flags.everywhere", unscoped: true)]).GetRequiredService<Dispatcher>());

        Assert.Contains("flags.everywhere is [Gated(typeof(BetaReports))], but it's unscoped", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Asked_with_nothing_to_answer_it_IFlags_says_how_to_have_one()
    {
        using var scope = new ServiceCollection().BuildServiceProvider().CreateScope();
        var flags = new Flags(scope.ServiceProvider, new FlagDeclarations([], [typeof(Fixture.BetaReports)]), new CurrentOperation());

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => flags.IsOnAsync("reports.beta", "acme", checkedFor: null, Ct));
        var outside = await Assert.ThrowsAsync<InvalidOperationException>(() => flags.IsOnAsync<Fixture.BetaReports>(Ct));

        Assert.StartsWith("IFlags was asked whether reports.beta is on, and nothing answers it", refused.Message, StringComparison.Ordinal);
        Assert.StartsWith("IFlags.IsOnAsync was called outside an operation", outside.Message, StringComparison.Ordinal);
    }
}
