using System.Text.Json;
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

    internal static readonly OperationDescriptor[] Part =
    [
        Of<Fixture.Report, int>("flags.report"), Of<Fixture.Export, int>("flags.export"), Of<Fixture.Search, int>("flags.search"),
        Of<Fixture.ReadBeta, bool>("flags.read"),
        OperationDescriptor.CreateSubscription<Fixture.Feed, int>("flags.feed", "", "member", platform: false,
            metadata: [.. typeof(Fixture.Feed).GetCustomAttributes(inherit: false).OfType<Attribute>()]),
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
                .AddScoped<IOperationHandler<Fixture.ReadBeta, bool>, Fixture.ReadBetaHandler>()
                .AddScoped<ISubscriptionHandler<Fixture.Feed, int>, Fixture.FeedHandler>();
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
        // The Host's own start, the dispatcher not yet made.
        var atStart = await Assert.ThrowsAsync<InvalidOperationException>(() => StartChecks.RunAsync(Services(asks: null), Ct));

        Assert.Contains("flags.report declares [Gated(typeof(BetaReports))], and the app doesn't compose Levee.Plans nor register an IFlagSource", refused.Message, StringComparison.Ordinal);
        Assert.Contains("services.AddSingleton<IFlagSource, YourFlagSource>()", refused.Message, StringComparison.Ordinal);
        Assert.Contains("flags.report declares [Gated(typeof(BetaReports))]", atStart.Message, StringComparison.Ordinal);
        Assert.NotNull(Dispatcher(new FlagAsks()));
        await StartChecks.RunAsync(Services(new FlagAsks()), Ct);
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

        Assert.Equal(["flags.report", "flags.export", "flags.read", "flags.feed"], acme);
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
    public async Task A_stream_behind_the_flag_is_refused_at_its_recheck_once_the_source_turns_it_off()
    {
        var asks = new FlagAsks();
        var dispatcher = Dispatcher(asks);
        var caller = new Granted("ada");
        var opened = (await dispatcher.OpenFromClientAsync(Entry.Http, "flags.feed", JsonSerializer.SerializeToElement(new { tenant = "acme" }), caller, Ct)).Value;

        var held = await dispatcher.RecheckAsync(opened, caller, Ct);
        asks.On["reports.beta"] = [];
        var ended = await dispatcher.RecheckAsync(opened, caller, Ct);

        Assert.Null(held);
        Assert.Equal(LeveeErrors.FlagOff, ended?.Code);
    }

    [Fact]
    public void Where_the_source_answers_without_Levee_Plans_a_gate_outside_a_partition_still_refuses_the_start()
    {
        var refused = Assert.Throws<InvalidOperationException>(() => Services(new FlagAsks(),
        [
            Of<Fixture.Everywhere, int>("flags.everywhere", unscoped: true),
            OperationDescriptor.Create<Fixture.Report, int>("flags.parent", "", "member", Effects.Read, Idempotency.Safe, platform: false,
                metadata: [.. typeof(Fixture.Report).GetCustomAttributes(inherit: false).OfType<Attribute>()], level: ScopeLevel.Parent),
        ]).GetRequiredService<Dispatcher>());

        Assert.Contains("flags.everywhere is [Gated(typeof(BetaReports))], but it's unscoped", refused.Message, StringComparison.Ordinal);
        Assert.Contains("flags.parent is [Gated(typeof(BetaReports))], but it runs at its parent's level", refused.Message, StringComparison.Ordinal);
    }

    /// <summary>A container that can't say what's registered: only what it resolves.</summary>
    private sealed class Unprobed(IServiceProvider inner) : IServiceProvider
    {
        public object? GetService(Type serviceType) => serviceType == typeof(IServiceProviderIsService) ? null : inner.GetService(serviceType);
    }

    private sealed class PlansSayOn : IModuleFlags
    {
        public Task<bool> IsOnAsync(string flag, string partition, CancellationToken ct) => Task.FromResult(true);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public async Task In_a_container_that_cant_say_what_it_registers_the_compositions_registrations_say_whether_a_source_answers(bool registered, bool keyed)
    {
        // An app of no Levee module, as its generated AddLeveeOperations composes it.
        var services = new ServiceCollection().AddLevee(new OperationCatalog([])).AddSingleton<IModuleFlags, PlansSayOn>();
        if (registered)
        {
            services.AddScoped<IFlagSource>(_ => null!);
        }
        if (keyed)
        {
            services.AddKeyedScoped<IFlagSource>("elsewhere", (_, _) => null!);
        }
        using var scope = services.BuildServiceProvider().CreateScope();
        var flags = new Flags(new Unprobed(scope.ServiceProvider), new FlagDeclarations([], [typeof(Fixture.BetaReports)]), new CurrentOperation());

        var asked = flags.IsOnAsync("reports.beta", "acme", checkedFor: null, Ct);

        if (registered)
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() => asked);
        }
        else
        {
            Assert.True(await asked);
        }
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
