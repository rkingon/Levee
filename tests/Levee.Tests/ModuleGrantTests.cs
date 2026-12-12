using System.Runtime.CompilerServices;
using System.Text.Json;
using Levee.Generated;
using Microsoft.Extensions.DependencyInjection;

namespace Levee.Tests;

/// <summary>A stream in no one's scope: what a caller held to a parent never keeps open.</summary>
[Operation("probe.module_ticks", "member", Unscoped = true)]
public sealed record ModuleTicks(int Count) : ISubscription<Tick>;

internal sealed class ModuleTicksHandler : ISubscriptionHandler<ModuleTicks, Tick>
{
    public async IAsyncEnumerable<Tick> SubscribeAsync(ModuleTicks subscription, SubscriptionContext context, [EnumeratorCancellation] CancellationToken ct)
    {
        await Task.Yield();
        yield return new Tick(1);
    }
}

/// <summary>A module's grant of "member": to its callers in good standing, whom it records being asked about.</summary>
internal sealed class ModuleGrant : IAccessGrants
{
    public HashSet<string> Standing { get; } = ["module-ada", "module-suspended"];

    public List<string> Asked { get; } = [];

    public IReadOnlyCollection<string> Words => ["member"];

    public ValueTask<bool> GrantsAsync(AccessRequest request, CancellationToken ct)
    {
        Asked.Add(request.Operation.Name);
        return ValueTask.FromResult(Standing.Contains(request.Principal.Subject));
    }
}

internal sealed class OtherModuleGrant : IAccessGrants
{
    public IReadOnlyCollection<string> Words => ["member"];

    public ValueTask<bool> GrantsAsync(AccessRequest request, CancellationToken ct) => ValueTask.FromResult(true);
}

internal sealed class GrantOf(params string[] words) : IAccessGrants
{
    public IReadOnlyCollection<string> Words => words;

    public ValueTask<bool> GrantsAsync(AccessRequest request, CancellationToken ct) => ValueTask.FromResult(true);
}

/// <summary>
/// The app's policy: refuses a suspended caller whatever a module grants, grants its operator what no module does, accepts
/// what a module granted, and hides probe.echo from every listing.
/// </summary>
[Refuses("access.suspended", "access.unknown")]
internal sealed class AcceptsModules : IAccessPolicy
{
    public List<bool> Granted { get; } = [];

    public ValueTask<Error?> AuthorizeAsync(AccessRequest request, CancellationToken ct)
    {
        Granted.Add(request.ModuleGranted);
        return ValueTask.FromResult((request.Operation.Access, request.Principal) switch
        {
            (_, { Subject: "module-suspended" }) => Error.Forbidden("access.suspended", "Suspended."),
            (_, { Subject: "operator" }) => null,
            _ when request.ModuleGranted => null,
            _ => Error.Forbidden("access.unknown", "Not granted."),
        });
    }

    public ValueTask<bool> ListsAsync(Principal principal, OperationDescriptor operation, CancellationToken ct) =>
        ValueTask.FromResult(operation.Name != "probe.echo");
}

/// <summary>Closed for maintenance: refuses every call, whatever a module grants.</summary>
[Refuses("access.maintenance")]
internal sealed class Maintenance : IAccessPolicy
{
    public ValueTask<Error?> AuthorizeAsync(AccessRequest request, CancellationToken ct) =>
        ValueTask.FromResult<Error?>(Error.Forbidden("access.maintenance", "Closed."));
}

/// <summary>A module's grants, asked for its own words before the app's policy, which still decides every call.</summary>
public sealed class ModuleGrantTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly Granted Ada = new("module-ada");

    private static (Dispatcher Dispatcher, ModuleGrant Grant, AcceptsModules Policy) Build(Action<IServiceCollection>? more = null, IAccessPolicy? policy = null)
    {
        var grant = new ModuleGrant();
        var accepts = new AcceptsModules();
        var provider = DispatcherTests.Services(new Store(), new Outcomes(), more: s =>
        {
            s.AddSingleton(policy ?? accepts).AddSingleton<IAccessGrants>(grant);
            more?.Invoke(s);
        });
        return (provider.GetRequiredService<Dispatcher>(), grant, accepts);
    }

    [Fact]
    public async Task A_module_grant_runs_the_call_where_the_app_accepts_what_modules_grant()
    {
        var (dispatcher, grant, policy) = Build();

        var said = await dispatcher.SendAsync(new Echo("hi"), Ada, Ct);

        Assert.Equal("hi", said.Value.Said);
        Assert.Equal(["probe.echo"], grant.Asked);
        Assert.Equal([true], policy.Granted);
    }

    [Fact]
    public async Task The_app_refuses_what_a_module_grants_by_its_own_arms()
    {
        var (dispatcher, _, _) = Build();
        var (closed, _, _) = Build(policy: new Maintenance());

        var suspended = await dispatcher.SendAsync(new Echo("hi"), new Granted("module-suspended"), Ct);
        var maintenance = await closed.SendAsync(new Echo("hi"), Ada, Ct);

        Assert.Equal("access.suspended", suspended.Error?.Code);
        Assert.Equal("access.maintenance", maintenance.Error?.Code);
    }

    [Fact]
    public async Task What_a_module_doesnt_grant_the_app_decides_as_any_other_call()
    {
        var (dispatcher, _, policy) = Build();

        var stranger = await dispatcher.SendAsync(new Echo("hi"), new Granted("stranger"), Ct);
        var operatorSaid = await dispatcher.SendAsync(new Echo("hi"), new Granted("operator"), Ct);

        Assert.Equal("access.unknown", stranger.Error?.Code);
        Assert.Equal("hi", operatorSaid.Value.Said);
        Assert.Equal([false, false], policy.Granted);
    }

    [Fact]
    public async Task A_word_no_module_answers_is_the_apps_alone()
    {
        var (dispatcher, grant, policy) = Build();

        var reset = await dispatcher.SendAsync(new Reset(), Ada, Ct);

        Assert.Equal("access.unknown", reset.Error?.Code);
        Assert.Empty(grant.Asked);
        Assert.Equal([false], policy.Granted);
    }

    [Fact]
    public async Task Scope_a_credentials_limit_and_the_apps_admissions_hold_whatever_a_module_grants()
    {
        var (dispatcher, grant, _) = Build();
        var (admitting, _, _) = Build(s => s.AddScoped<IAdmission, RefuseEverything>());
        grant.Standing.Add("key");

        var anonymous = await dispatcher.SendAsync(new Echo("hi"), new AnonymousPrincipal(), Ct);
        var limited = await dispatcher.SendAsync(new Echo("hi"), new Limited("key", "acme", new HashSet<string> { "platform" }), Ct);
        var admitted = await admitting.SendAsync(new Echo("hi"), Ada, Ct);

        Assert.Equal(ErrorKind.Unauthenticated, anonymous.Error?.Kind);
        Assert.Equal(LeveeErrors.AccessNotGranted, limited.Error?.Code);
        Assert.Equal("admission.closed", admitted.Error?.Code);
    }

    [Fact]
    public async Task A_job_is_enqueued_by_what_the_module_and_the_app_decide()
    {
        var (dispatcher, _, _) = Build();
        var (closed, _, _) = Build(policy: new Maintenance());

        var enqueued = await dispatcher.AuthorizeScopeAsync(new Echo("hi"), Ada, Ct);
        var stranger = await dispatcher.AuthorizeScopeAsync(new Echo("hi"), new Granted("stranger"), Ct);
        var refused = await closed.AuthorizeScopeAsync(new Echo("hi"), Ada, Ct);

        Assert.True(enqueued.IsSuccess);
        Assert.Equal("access.unknown", stranger.Error?.Code);
        Assert.Equal("access.maintenance", refused.Error?.Code);
    }

    [Fact]
    public async Task A_stream_a_module_grants_is_refused_on_its_recheck_once_the_grant_is_withdrawn()
    {
        var (dispatcher, grant, _) = Build();
        var opened = (await dispatcher.OpenFromClientAsync(Entry.Http, "probe.ticks", JsonSerializer.SerializeToElement(new { count = 1 }), Ada, Ct)).Value;

        var held = await dispatcher.RecheckAsync(opened, Ada, Ct);
        grant.Standing.Remove(Ada.Subject);
        var withdrawn = await dispatcher.RecheckAsync(opened, Ada, Ct);

        Assert.Null(held);
        Assert.Equal("access.unknown", withdrawn?.Code);
    }

    [Fact]
    public async Task A_stream_its_caller_could_no_longer_open_is_refused_on_its_recheck()
    {
        var (dispatcher, _, _) = Build();
        var opened = (await dispatcher.OpenFromClientAsync(Entry.Http, "probe.module_ticks", JsonSerializer.SerializeToElement(new { count = 1 }), Ada, Ct)).Value;

        var held = await dispatcher.RecheckAsync(opened, Ada, Ct);
        var parent = await dispatcher.RecheckAsync(opened, new HeldToParent(Ada.Subject, "org-1"), Ct);

        Assert.Null(held);
        Assert.Equal(LeveeErrors.ParentElsewhere, parent?.Code);
    }

    [Fact]
    public async Task A_listing_is_the_apps_whatever_a_module_grants()
    {
        var (dispatcher, _, _) = Build();

        var listed = await dispatcher.ListedAsync(Ada, LeveeComposition.Catalog.All, Ct);
        var called = await dispatcher.SendAsync(new Echo("hi"), Ada, Ct);

        Assert.DoesNotContain(listed.Value, o => o.Name == "probe.echo");
        Assert.Equal("hi", called.Value.Said);
    }

    [Fact]
    public void A_word_two_modules_answer_is_refused_as_the_dispatcher_is_resolved()
    {
        var refused = Assert.Throws<InvalidOperationException>(() => Build(s => s.AddSingleton<IAccessGrants, OtherModuleGrant>()));

        Assert.Contains("The access word 'member' is answered by ModuleGrant and by OtherModuleGrant", refused.Message, StringComparison.Ordinal);
        Assert.Contains("Fix: answer it in one IAccessGrants", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_word_no_operation_declares_is_refused()
    {
        var refused = Assert.Throws<InvalidOperationException>(() => Build(s => s.AddSingleton<IAccessGrants>(new GrantOf("sso-system"))));

        Assert.Contains("GrantOf answers the access word 'sso-system', which no operation in the catalog declares", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_word_whose_operations_another_assembly_handles_is_refused()
    {
        // A grant in an assembly of its own, as the app's or another module's would be: none of the catalog's handlers are its.
        var elsewhere = System.Reflection.DispatchProxy.Create<IAccessGrants, ElsewhereGrant>();

        var provider = DispatcherTests.Services(new Store(), new Outcomes(), more: s => s.AddSingleton<IAccessPolicy, AcceptsModules>().AddSingleton(elsewhere));

        var refused = Assert.Throws<InvalidOperationException>(provider.GetRequiredService<Dispatcher>);

        Assert.Contains("answers the access word 'member', and probe.", refused.Message, StringComparison.Ordinal);
        Assert.Contains("declares it with no handler in", refused.Message, StringComparison.Ordinal);
        Assert.Contains("leave 'member' to the app's IAccessPolicy", refused.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("ModuleGrant answers", refused.Message, StringComparison.Ordinal);
    }
}

/// <summary>Claims "member" and grants it all, from the proxy's own assembly.</summary>
public class ElsewhereGrant : System.Reflection.DispatchProxy
{
    protected override object? Invoke(System.Reflection.MethodInfo? targetMethod, object?[]? args) =>
        targetMethod?.Name == "get_Words" ? new[] { "member" } : new ValueTask<bool>(true);
}
