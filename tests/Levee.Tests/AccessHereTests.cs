using System.Net;
using System.Text.Json;
using Levee.AspNetCore;
using Levee.Generated;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Levee.Tests;

/// <summary>A person signed in, a member of whichever partitions the store says.</summary>
public sealed record HerePerson(string Subject) : Principal(Subject), IMemberPrincipal;

/// <summary>A third-party client acting for a member, held to the partition and the words they consented to.</summary>
public sealed record HereConnector(string Subject, string ScopeKey, string Client, IReadOnlySet<string> Access) : Principal(Subject), IDelegatePrincipal;

/// <summary>A tenant's key, issued for its words alone.</summary>
public sealed record HereKey(string Subject, string ScopeKey, IReadOnlySet<string> Access) : Principal(Subject), IScopedPrincipal, IAccessLimitedPrincipal;

/// <summary>What a caller was told it may do here, and what it may hand out, read beside it.</summary>
public sealed record HereView(IReadOnlyList<string>? Access, IReadOnlyList<string>? Ceiling);

public sealed record KeptWords(string Tag, int Run, IReadOnlyList<string>? Words);

public sealed record LazyWords(string Tag, int Run, IEnumerable<string> Words);

[Operation("here.read", "here.read")]
public sealed record HereRead(string Tenant) : IOperation<HereView>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

[Operation("here.write", "here.write", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record HereWrite(string Tenant) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

[Operation("here.mine", "here.mine", CallerScoped = true)]
public sealed record HereMine : IOperation<int>;

[Operation("here.everywhere", "here.everywhere", Unscoped = true)]
public sealed record HereEverywhere : IOperation<HereView>;

[Operation("here.org", "here.org", Level = ScopeLevel.Parent)]
public sealed record HereOrg(string Organization) : IOperation<int>, IParentScopedOperation
{
    string IParentScopedOperation.ParentKey => Organization;
}

[Operation("here.kept", "here.member", CallerScoped = true)]
[Cached(Seconds = 60)]
public sealed record HereKept(string Tag) : IOperation<KeptWords>;

[Operation("here.shared", "here.member", CallerScoped = true)]
[Cached(Seconds = 60, Shared = true)]
public sealed record HereShared(string Tag) : IOperation<KeptWords>;

[Operation("here.child", "here.member", CallerScoped = true)]
public sealed record HereChild(string Tag) : IOperation<KeptWords>;

[Operation("here.lazy", "here.member", CallerScoped = true)]
[Cached(Seconds = 60, Shared = true)]
public sealed record HereLazy(string Tag) : IOperation<LazyWords>;

[Operation("here.admitted", "here.member", CallerScoped = true)]
[Cached(Seconds = 60, Shared = true)]
public sealed record HereAdmitted(string Tag) : IOperation<KeptWords>;

internal static class HereWords
{
    public static IReadOnlyList<string>? Of(IReadOnlySet<string>? words) => words?.Order(StringComparer.Ordinal).ToList();

    // An iterator, so the access is read only as the result is written.
    public static IEnumerable<string> Later(OperationContext context)
    {
        foreach (var word in context.Access ?? new HashSet<string>())
        {
            yield return word;
        }
    }
}

internal sealed class HereReadHandler(Dispatcher dispatcher, LeveeOptions options) : IOperationHandler<HereRead, HereView>
{
    public Task<Result<HereView>> HandleAsync(HereRead operation, OperationContext context, CancellationToken ct) =>
        Task.FromResult<Result<HereView>>(new HereView(HereWords.Of(context.Access), HereWords.Of(CredentialLimits.HeldBy(context, dispatcher.Catalog, options))));
}

internal sealed class HereWriteHandler : IOperationHandler<HereWrite, Unit>
{
    public Task<Result<Unit>> HandleAsync(HereWrite operation, OperationContext context, CancellationToken ct) => Task.FromResult<Result<Unit>>(Unit.Value);
}

internal sealed class HereMineHandler : IOperationHandler<HereMine, int>
{
    public Task<Result<int>> HandleAsync(HereMine operation, OperationContext context, CancellationToken ct) => Task.FromResult<Result<int>>(1);
}

internal sealed class HereEverywhereHandler : IOperationHandler<HereEverywhere, HereView>
{
    public Task<Result<HereView>> HandleAsync(HereEverywhere operation, OperationContext context, CancellationToken ct) =>
        Task.FromResult<Result<HereView>>(new HereView(HereWords.Of(context.Access), null));
}

internal sealed class HereOrgHandler : IOperationHandler<HereOrg, int>
{
    public Task<Result<int>> HandleAsync(HereOrg operation, OperationContext context, CancellationToken ct) => Task.FromResult<Result<int>>(1);
}

internal sealed class HereKeptHandler : IOperationHandler<HereKept, KeptWords>
{
    public Task<Result<KeptWords>> HandleAsync(HereKept operation, OperationContext context, CancellationToken ct) =>
        Task.FromResult<Result<KeptWords>>(new KeptWords(operation.Tag, Runs.Next($"here.kept:{operation.Tag}"), HereWords.Of(context.Access)));
}

internal sealed class HereSharedHandler(Dispatcher dispatcher) : IOperationHandler<HereShared, KeptWords>
{
    // Reads nothing of its caller itself: the call it sends does, out of the build's sight.
    public async Task<Result<KeptWords>> HandleAsync(HereShared operation, OperationContext context, CancellationToken ct)
    {
        var child = await dispatcher.SendAsync(new HereChild(operation.Tag), context.Principal, ct);
        return child.IsSuccess ? child.Value with { Run = Runs.Next($"here.shared:{operation.Tag}") } : child.Error;
    }
}

internal sealed class HereChildHandler : IOperationHandler<HereChild, KeptWords>
{
    public Task<Result<KeptWords>> HandleAsync(HereChild operation, OperationContext context, CancellationToken ct) =>
        Task.FromResult<Result<KeptWords>>(new KeptWords(operation.Tag, 0, HereWords.Of(context.Access)));
}

internal sealed class HereLazyHandler : IOperationHandler<HereLazy, LazyWords>
{
    public Task<Result<LazyWords>> HandleAsync(HereLazy operation, OperationContext context, CancellationToken ct) =>
        Task.FromResult<Result<LazyWords>>(new LazyWords(operation.Tag, Runs.Next($"here.lazy:{operation.Tag}"), HereWords.Later(context)));
}

internal sealed class HereAdmittedHandler : IOperationHandler<HereAdmitted, KeptWords>
{
    public Task<Result<KeptWords>> HandleAsync(HereAdmitted operation, OperationContext context, CancellationToken ct) =>
        Task.FromResult<Result<KeptWords>>(new KeptWords(operation.Tag, Runs.Next($"here.admitted:{operation.Tag}"), null));
}

/// <summary>What an admission was told of its caller's access, and what it may hand out, beside it.</summary>
internal sealed class AdmissionSaw
{
    public List<(IReadOnlyList<string>? Access, IReadOnlyList<string>? Ceiling)> Seen { get; } = [];
}

/// <summary>Refuses <see cref="HereAdmitted"/> to a caller whose credential carries "blocked": decided by the caller's access.</summary>
[Refuses("admission.closed")]
internal sealed class AccessAdmission(Dispatcher dispatcher, LeveeOptions options, AdmissionSaw saw) : IAdmission
{
    public Task<Error?> AdmitAsync(IOperation operation, OperationContext context, CancellationToken ct)
    {
        if (operation is not HereAdmitted)
        {
            return Task.FromResult<Error?>(null);
        }
        saw.Seen.Add((HereWords.Of(context.Access), HereWords.Of(CredentialLimits.HeldBy(context, dispatcher.Catalog, options))));
        return Task.FromResult(context.Access?.Contains("blocked") == true ? Error.Forbidden("admission.closed", "Not this caller.") : null);
    }
}

/// <summary>
/// What a caller may do here (<see cref="OperationContext.Access"/>): what its roles here grant and its credential allows, never
/// kept in a cached read; and a listing at a place, hiding what the caller's roles there don't grant.
/// </summary>
public sealed class AccessHereTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly Store _store = new();
    private readonly KeptReads _kept = new();
    private readonly AdmissionSaw _saw = new();

    private static readonly string[] Here = ["here.read", "here.write", "here.mine", "here.everywhere", "here.org"];

    private Dispatcher Build() => new ServiceCollection()
        .AddSingleton(_store)
        .AddSingleton(_saw)
        .AddSingleton<IOperationOutcome>(new Outcomes())
        .AddSingleton(typeof(Microsoft.Extensions.Logging.ILogger<>), typeof(NullLogger<>))
        .AddSingleton<IAccessPolicy, ListsAllGrantsAll>()
        .AddScoped<IUnitOfWorkFactory, FakeUnitOfWorkFactory>()
        .AddSingleton<IReadCache>(_kept)
        .AddScoped<IAdmission, AccessAdmission>()
        .AddLeveeOperations(new ConfigurationBuilder().AddInMemoryCollection([new("Probe:Greeter", "en")]).Build(),
            o => o.Membership(m => m.Role("lead", "here.member", "here.read", "here.write", "here.mine", "here.org").Role("viewer", "here.member", "here.read")))
        .BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true })
        .GetRequiredService<Dispatcher>();

    private static string Tag() => Guid.NewGuid().ToString("N");

    private static HashSet<string> Words(params string[] words) => new(words, StringComparer.Ordinal);

    [Fact]
    public async Task A_member_is_told_what_their_roles_here_grant_held_to_their_credential_and_the_same_as_what_they_may_hand_out()
    {
        var dispatcher = Build();
        _store.Roles = ["viewer"];

        var viewer = await dispatcher.SendAsync(new HereRead("acme"), new HerePerson("pat"), Ct);
        var consented = await dispatcher.SendAsync(new HereRead("acme"), new HereConnector("pat", "acme", "client", Words("here.read", "here.write")), Ct);
        _store.Roles = ["viewer", "lead"];
        var both = await dispatcher.SendAsync(new HereRead("acme"), new HerePerson("pat"), Ct);
        var key = await dispatcher.SendAsync(new HereRead("acme"), new HereKey("key", "acme", Words("here.read", "here.member")), Ct);
        var platform = await dispatcher.SendAsync(new HereEverywhere(), new SystemPrincipal("ops"), Ct);

        Assert.Equal(["here.member", "here.read"], viewer.Value.Access);
        Assert.Equal(viewer.Value.Ceiling, viewer.Value.Access);
        // What the member consented to, of what their roles grant: here.write is consented, but no role of theirs grants it.
        Assert.Equal(["here.read"], consented.Value.Access);
        Assert.Equal(consented.Value.Ceiling, consented.Value.Access);
        Assert.Equal(["here.member", "here.mine", "here.org", "here.read", "here.write"], both.Value.Access);
        Assert.Equal(both.Value.Ceiling, both.Value.Access);
        // A credential that's no member's: its own words.
        Assert.Equal((IReadOnlyList<string>)["here.member", "here.read"], key.Value.Access);
        // Nothing limits the platform: the policy alone decides.
        Assert.Null(platform.Value.Access);
    }

    [Fact]
    public async Task A_read_that_reads_its_callers_access_is_never_kept_for_them_or_anyone()
    {
        var dispatcher = Build();
        var tag = Tag();
        var (ada, grace) = (new HereKey("ada", "acme:live", Words("here.member", "a")), new HereKey("grace", "acme:live", Words("here.member", "g")));

        var first = await dispatcher.SendAsync(new HereKept(tag), ada, Ct);
        var again = await dispatcher.SendAsync(new HereKept(tag), ada, Ct);
        var sharedAda = await dispatcher.SendAsync(new HereShared(tag), ada, Ct);
        var sharedGrace = await dispatcher.SendAsync(new HereShared(tag), grace, Ct);
        var lazyAda = await dispatcher.SendAsync(new HereLazy(tag), ada, Ct);
        var lazyGrace = await dispatcher.SendAsync(new HereLazy(tag), grace, Ct);

        Assert.Equal((1, 2), (first.Value.Run, again.Value.Run));
        // A call it sends read it, and a result it answers reads it as it's written: each caller's own, every time.
        Assert.Equal(["a", "here.member"], sharedAda.Value.Words);
        Assert.Equal(["g", "here.member"], sharedGrace.Value.Words);
        Assert.Equal((1, 2), (sharedAda.Value.Run, sharedGrace.Value.Run));
        Assert.Equal(["a", "here.member"], lazyAda.Value.Words.Order(StringComparer.Ordinal));
        Assert.Equal(["g", "here.member"], lazyGrace.Value.Words.Order(StringComparer.Ordinal));
        Assert.Equal((1, 2), (lazyAda.Value.Run, lazyGrace.Value.Run));
        Assert.Empty(_kept.Sets);
    }

    [Fact]
    public async Task An_admission_reading_the_callers_access_leaves_a_shared_read_kept()
    {
        var dispatcher = Build();
        var tag = Tag();
        var (ada, grace, stranger) = (new HereKey("ada", "acme:live", Words("here.member", "a")), new HereKey("grace", "acme:live", Words("here.member", "g")),
            new HereKey("stranger", "acme:live", Words("here.member", "blocked")));

        var miss = await dispatcher.SendAsync(new HereAdmitted(tag), ada, Ct);
        var hit = await dispatcher.SendAsync(new HereAdmitted(tag), grace, Ct);
        var refused = await dispatcher.SendAsync(new HereAdmitted(tag), stranger, Ct);

        Assert.Equal((1, 1), (miss.Value.Run, hit.Value.Run));
        Assert.Single(_kept.Sets);
        Assert.Equal("admission.closed", refused.Error?.Code);
        Assert.Equal([["a", "here.member"], ["a", "here.member"], ["g", "here.member"], ["g", "here.member"]], _saw.Seen.Take(2).SelectMany(s => new[] { s.Access, s.Ceiling }));
    }

    [Fact]
    public async Task A_member_naming_a_place_is_listed_there_only_what_their_roles_grant_and_naming_none_what_the_policy_lists()
    {
        var dispatcher = Build();
        var person = new HerePerson("pat");
        _store.Roles = ["viewer"];

        var nowhere = await ListedAsync(dispatcher, person, null);
        var begunNowhere = _store.Begun.Count;
        var here = await ListedAsync(dispatcher, person, ListingPlace.InScope("acme"));
        var unit = _store.Begun.Last();
        var organization = await ListedAsync(dispatcher, person, ListingPlace.AtParent("org"));
        _store.Roles = null;
        var stranger = await dispatcher.ListedAsync(person, dispatcher.Catalog.All, Ct, ListingPlace.InScope("acme"));

        Assert.Equal(Here.Order(), nowhere.Order());
        Assert.Equal(0, begunNowhere);
        // A partition's operation whose input names it is the viewer's roles' there; one in the caller's own scope (it has none),
        // every scope's, and an organization's level's are no membership's here.
        Assert.Equal(["here.everywhere", "here.mine", "here.org", "here.read"], here.Order());
        Assert.True(unit is { Key: "acme", ReadOnly: true });
        Assert.Equal(["here.everywhere", "here.mine", "here.read", "here.write"], organization.Order());
        Assert.Equal(LeveeErrors.NotAMember, stranger.Error?.Code);
    }

    [Fact]
    public async Task A_delegate_is_listed_at_its_own_partition_by_its_members_roles_there_and_names_no_other()
    {
        var dispatcher = Build();
        var consented = new HereConnector("pat", "acme", "client", Words("here.read", "here.write", "here.mine", "here.everywhere"));
        _store.Roles = ["viewer"];

        var viewer = await ListedAsync(dispatcher, consented, null);
        _store.Roles = ["lead"];
        var lead = await ListedAsync(dispatcher, consented, null);
        var named = await ListedAsync(dispatcher, consented, ListingPlace.InScope("acme"));
        var other = await dispatcher.ListedAsync(consented, dispatcher.Catalog.All, Ct, ListingPlace.InScope("globex"));
        var parent = await dispatcher.ListedAsync(consented, dispatcher.Catalog.All, Ct, ListingPlace.AtParent("org"));

        // In its own scope: the scope-run operation is its member's roles' there too.
        Assert.Equal(["here.everywhere", "here.read"], viewer.Order());
        Assert.Equal(["here.everywhere", "here.mine", "here.read", "here.write"], lead.Order());
        Assert.Equal(lead.Order(), named.Order());
        Assert.Equal([LeveeErrors.ScopeViolation, LeveeErrors.ScopeViolation], new[] { other.Error, parent.Error }.Select(e => e?.Code));
    }

    [Fact]
    public async Task Only_a_member_names_a_place_to_be_listed_at()
    {
        var dispatcher = Build();
        _store.Roles = ["lead"];

        var key = await dispatcher.ListedAsync(new HereKey("key", "acme", Words("here.read")), dispatcher.Catalog.All, Ct, ListingPlace.InScope("acme"));
        var platform = await dispatcher.ListedAsync(new SystemPrincipal("ops"), dispatcher.Catalog.All, Ct, ListingPlace.InScope("acme"));

        Assert.Equal([LeveeErrors.ScopeViolation, LeveeErrors.ScopeViolation], new[] { key.Error, platform.Error }.Select(e => e?.Code));
    }

    private static async Task<List<string>> ListedAsync(Dispatcher dispatcher, Principal caller, ListingPlace? place)
    {
        var listed = await dispatcher.ListedAsync(caller, dispatcher.Catalog.All, Ct, place);
        Assert.True(listed.IsSuccess, listed.Error?.Message);
        return [.. listed.Value.Select(o => o.Name).Where(Here.Contains)];
    }

    [Fact]
    public async Task Get_ops_lists_at_the_place_its_query_names_under_a_path_base_and_keeps_every_answer_private()
    {
        var store = new Store { Roles = ["viewer"] };
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Configuration["Probe:Greeter"] = "en";
        builder.Services.AddSingleton(store)
            .AddSingleton<IAccessPolicy, ListsAllGrantsAll>()
            .AddScoped<IUnitOfWorkFactory, FakeUnitOfWorkFactory>()
            .AddLeveeOperations(builder.Configuration, o =>
            {
                o.Paths.Operations = "/api/ops";
                o.Membership(m => m.Role("lead", "here.member", "here.read", "here.write").Role("viewer", "here.member", "here.read"));
            });
        await using var app = builder.Build();
        app.UsePathBase("/base");
        app.Use((http, next) =>
        {
            http.Response.Headers.CacheControl = "public, s-maxage=60";
            return next(http);
        });
        app.MapLeveeOperations(http => http.Request.Headers.Authorization.ToString() switch
        {
            "Bearer pat" => new HerePerson("pat"),
            "Bearer key" => new HereKey("key", "acme", new HashSet<string>(["here.read"])),
            _ => null,
        });
        await app.StartAsync(Ct);
        using var http = app.GetTestClient();

        async Task<(HttpStatusCode Status, string? Cache, JsonElement Body)> GetAsync(string query, string who)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, new Uri($"/base/api/ops{query}", UriKind.Relative));
            request.Headers.Authorization = new("Bearer", who);
            using var response = await http.SendAsync(request, Ct);
            return (response.StatusCode, response.Headers.CacheControl?.ToString(), JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct)).RootElement.Clone());
        }

        static string[] Named(JsonElement body) => [.. body.EnumerateArray().Select(o => o.GetProperty("name").GetString()!).Where(Here.Contains).Order()];

        var everywhere = await GetAsync("", "pat");
        var here = await GetAsync("?scope=acme", "pat");
        var both = await GetAsync("?scope=acme&parent=org", "pat");
        var twice = await GetAsync("?scope=acme&scope=globex", "pat");
        var blank = await GetAsync("?scope=%20", "pat");
        var byKey = await GetAsync("?scope=acme", "key");

        Assert.Equal(Here.Order(), Named(everywhere.Body));
        Assert.Equal(["here.everywhere", "here.mine", "here.org", "here.read"], Named(here.Body));
        Assert.Equal([HttpStatusCode.BadRequest, HttpStatusCode.BadRequest, HttpStatusCode.BadRequest], new[] { both.Status, twice.Status, blank.Status });
        Assert.Equal("input.invalid", both.Body.GetProperty("code").GetString());
        Assert.Equal((HttpStatusCode.Forbidden, LeveeErrors.ScopeViolation), (byKey.Status, byKey.Body.GetProperty("code").GetString()));
        // A refusal is the caller's own too: no shared cache keeps it.
        Assert.All(new[] { everywhere, here, both, byKey }, r => Assert.Equal("private", r.Cache));
    }
}
