using System.Collections.Concurrent;
using Levee.EntityFrameworkCore;
using Levee.Identity;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Levee.IntegrationTests;

/// <summary>
/// A tenant's own provider, its scheme named by the tenant's partition and its row's id: the provider read, its secret opened
/// and its trust read in that partition alone, so its row is the tenant's, in a table isolated by it, and a name saying
/// another partition reads nothing of it.
/// </summary>
public sealed partial class IdentityHostTests
{
    private static string TenantKey() => "t" + Guid.NewGuid().ToString("N")[..12];

    private static void TenantNamed(SignInMethods m) => Codes(m.ExternalLogins(name => new ReadTenantScheme(name), (SuppliedProvider p) => Scheme(p)));

    /// <summary>The tenant's own write enters its provider's secret, in its own scope.</summary>
    private static async Task KeepInAsync(WebApplication app, string tenant, Guid id, string issuer, string secret)
    {
        var kept = await app.Services.GetRequiredService<Dispatcher>().SendAsync(new KeepSignOnClient(id, issuer, secret, tenant), new SystemPrincipal("levee.identity"), Ct);
        Assert.True(kept.IsSuccess, kept.IsSuccess ? null : kept.Error.Message);
    }

    [Fact]
    public async Task A_tenants_own_confidential_provider_is_read_and_its_secret_opened_in_the_partition_its_name_says()
    {
        var db = await DatabaseAsync();
        await SignOnTableAsync(db);
        var (provider, tenant, id, keys) = (Provider(), TenantKey(), Guid.NewGuid(), Keys());
        var name = Levee.SchemeName.Of(tenant, id);
        Supply(name, provider, confidential: true);
        await using var app = await HostAsync(db, TenantNamed, context: SignOnContext, services: Reaching(keys, provider));
        var secret = $"secret-{Guid.NewGuid():N}";
        await KeepInAsync(app, tenant, id, provider.Authority, secret);

        OfferedScheme? offered;
        await using (var scope = app.Services.CreateAsyncScope())
        {
            offered = await scope.ServiceProvider.GetRequiredService<ExternalSchemes>().FindAsync(name, Ct);
        }
        using var landed = await CalledBackFromAsync(app, provider, name);

        Assert.Equal(tenant, offered?.Scope?.Key);
        Assert.DoesNotContain("didn't finish", await TextAsync(landed), StringComparison.Ordinal);
        Assert.Equal([secret], provider.Secrets);
        Assert.All(TenantSchemes.Ran.Where(r => r.Name == name), r => Assert.Equal(tenant, r.Scope));
    }

    [Fact]
    public async Task A_name_saying_another_partition_opens_nothing_of_the_tenants_row()
    {
        var db = await DatabaseAsync();
        await SignOnTableAsync(db);
        var (provider, tenant, forger, id, keys) = (Provider(), TenantKey(), TenantKey(), Guid.NewGuid(), Keys());
        // The forger's name for the tenant's row, its read answering the tenant's provider as a read that never looks would.
        var forged = Levee.SchemeName.Of(forger, id);
        Supply(forged, provider, confidential: true);
        await using var app = await HostAsync(db, TenantNamed, context: SignOnContext, services: Reaching(keys, provider));
        await KeepInAsync(app, tenant, id, provider.Authority, "the-tenants");

        using var landed = await CalledBackFromAsync(app, provider, forged);

        Assert.Contains("didn't finish", await TextAsync(landed), StringComparison.Ordinal);
        Assert.Empty(provider.Secrets);
    }

    [Fact]
    public async Task A_read_the_app_makes_for_another_scope_than_its_names_partition_is_refused_before_it_runs()
    {
        var db = await DatabaseAsync();
        var (provider, keys) = (Provider(), Keys());
        var name = Levee.SchemeName.Of(TenantKey(), Guid.NewGuid());
        Supply(name, provider);
        // The read's scope is "sso:<name>", never the partition the name says.
        await using var app = await HostAsync(db, Supplied, services: Reaching(keys, provider));
        using var http = Client(app);

        using var challenged = await ChallengeAsync(http, name);

        Assert.StartsWith("/Identity/Account/Login", challenged.Headers.Location!.ToString(), StringComparison.Ordinal);
        Assert.False(SuppliedSchemes.Reads.ContainsKey(name));
    }

    [Theory]
    [InlineData("guid")]
    [InlineData("acme-sso")]
    public async Task A_name_saying_no_partition_posted_to_a_tenant_named_source_is_offered_nowhere_and_blames_no_read(string shape)
    {
        var db = await DatabaseAsync();
        var (provider, keys, logs) = (Provider(), Keys(), new LevelledLogs());
        var bare = shape == "guid" ? Guid.NewGuid().ToString("D") : $"{shape}-{Guid.NewGuid():N}";
        Supply(bare, provider);
        await using var app = await HostAsync(db, TenantNamed, services: s =>
        {
            Reaching(keys, provider)(s);
            s.AddSingleton<ILoggerProvider>(logs);
        });
        using var http = Client(app);

        using var challenged = await ChallengeAsync(http, bare);
        using var called = await http.GetAsync($"signin-external/{bare}?code=x&state=y", Ct);

        Assert.StartsWith("/Identity/Account/Login", challenged.Headers.Location!.ToString(), StringComparison.Ordinal);
        Assert.StartsWith("/Identity/Account/Login", called.Headers.Location!.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain(logs.Entries, e => e.Level >= LogLevel.Warning
            && (e.Message.Contains(bare, StringComparison.Ordinal) || e.Message.Contains(LeveeErrors.ScopeMissing, StringComparison.Ordinal)));
        Assert.DoesNotContain(TenantSchemes.Ran, r => r.Name == bare);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_scope_missing_that_isnt_the_names_is_the_apps_read_to_fix(bool partitioned)
    {
        var db = await DatabaseAsync();
        var (provider, keys, logs) = (Provider(), Keys(), new LevelledLogs());
        // A name saying its partition, read by a read naming no scope; or a bare one, read in a scope of its own by a read whose
        // handler's own read names none.
        var name = partitioned ? Levee.SchemeName.Of(TenantKey(), Guid.NewGuid()) : $"acme-sso-{Guid.NewGuid():N}";
        Supply(name, provider);
        await using var app = await HostAsync(db, m => Codes(partitioned
            ? m.ExternalLogins(n => new ReadScopelessScheme(n), (SuppliedProvider p) => Scheme(p))
            : m.ExternalLogins(n => new ReadForwardingScheme(n), (SuppliedProvider p) => Scheme(p))), services: s =>
        {
            Reaching(keys, provider)(s);
            s.AddSingleton<ILoggerProvider>(logs);
        });
        using var http = Client(app);

        using var challenged = await ChallengeAsync(http, name);

        Assert.StartsWith("/Identity/Account/Login", challenged.Headers.Location!.ToString(), StringComparison.Ordinal);
        Assert.Contains(logs.Entries, e => e.Level == LogLevel.Error
            && e.Message.StartsWith($"The external scheme {name} wasn't resolved: {(partitioned ? nameof(ReadScopelessScheme) : nameof(ReadForwardingScheme))} answered {LeveeErrors.ScopeMissing}",
                StringComparison.Ordinal)
            && e.Message.Contains("Fix:", StringComparison.Ordinal));
    }

    [Fact]
    public async Task What_a_tenant_named_reads_handler_sends_reads_its_partition_alone()
    {
        var db = await DatabaseAsync();
        var (provider, keys, tenant, other) = (Provider(), Keys(), TenantKey(), TenantKey());
        var (name, strayed) = (Levee.SchemeName.Of(tenant, Guid.NewGuid()), Levee.SchemeName.Of(tenant, Guid.NewGuid()));
        var (own, elsewhere) = (Levee.SchemeName.Of(tenant, Guid.NewGuid()), Levee.SchemeName.Of(other, Guid.NewGuid()));
        Supply(name, provider);
        Supply(strayed, provider);
        Supply(own, provider);
        Supply(elsewhere, provider);
        // Each answers what its handler reads through another read: one in its own partition, one in another's.
        TenantSchemes.Delegated[name] = own;
        TenantSchemes.Delegated[strayed] = elsewhere;
        await using var app = await HostAsync(db, m => Codes(m.ExternalLogins(n => new ReadDelegatingScheme(n), (SuppliedProvider p) => Scheme(p))),
            services: Reaching(keys, provider));

        OfferedScheme? kept, refused;
        await using (var scope = app.Services.CreateAsyncScope())
        {
            var schemes = scope.ServiceProvider.GetRequiredService<ExternalSchemes>();
            (kept, refused) = (await schemes.FindAsync(name, Ct), await schemes.FindAsync(strayed, Ct));
        }

        Assert.NotNull(kept);
        Assert.Null(refused);
        Assert.Contains(TenantSchemes.Ran, r => r == (own, tenant));
        Assert.DoesNotContain(TenantSchemes.Ran, r => r.Name == elsewhere);
    }

    [Fact]
    public async Task What_a_tenant_named_reads_handler_sends_is_never_answered_from_a_kept_read_filled_without_its_hold()
    {
        var db = await DatabaseAsync();
        var (provider, keys, tenant) = (Provider(), Keys(), TenantKey());
        var (own, strayed) = (Levee.SchemeName.Of(tenant, Guid.NewGuid()), Levee.SchemeName.Of(tenant, Guid.NewGuid()));
        Supply(own, provider);
        Supply(strayed, provider);
        // A kept read in the tenant's partition reading its own key for one, a subscope of it for the other, which a fill held
        // to nothing may, and the same generation covers.
        TenantSchemes.Reaches[own] = tenant;
        TenantSchemes.Reaches[strayed] = WorkScope.Partitioned(tenant, "department");
        await using var app = await HostAsync(db, m => Codes(m.ExternalLogins(n => new ReadThroughKeptScheme(n), (SuppliedProvider p) => Scheme(p))),
            services: Reaching(keys, provider));
        var dispatcher = app.Services.GetRequiredService<Dispatcher>();
        foreach (var name in (string[])[own, strayed])
        {
            for (var i = 0; i < 2; i++)
            {
                var filled = await dispatcher.SendAsync(new KeptTenantScheme(name), new SystemPrincipal("levee.identity"), Ct);
                Assert.True(filled.IsSuccess, filled.IsSuccess ? null : filled.Error.Message);
            }
        }
        var warm = (TenantSchemes.Kept.Count(n => n == own), TenantSchemes.Kept.Count(n => n == strayed));

        OfferedScheme? kept, refused;
        await using (var scope = app.Services.CreateAsyncScope())
        {
            var schemes = scope.ServiceProvider.GetRequiredService<ExternalSchemes>();
            (kept, refused) = (await schemes.FindAsync(own, Ct), await schemes.FindAsync(strayed, Ct));
        }

        Assert.Equal((1, 1), warm);
        Assert.NotNull(kept);
        Assert.Null(refused);
        Assert.Equal((2, 2), (TenantSchemes.Kept.Count(n => n == own), TenantSchemes.Kept.Count(n => n == strayed)));
    }

    [Fact]
    public async Task A_tenants_provider_provisioned_in_another_partition_than_its_names_is_offered_nowhere()
    {
        var db = await DatabaseAsync();
        var (provider, tenant, keys) = (Provider(), TenantKey(), Keys());
        var (own, elsewhere) = (Levee.SchemeName.Of(tenant, Guid.NewGuid()), Levee.SchemeName.Of(tenant, Guid.NewGuid()));
        Supply(own, provider);
        Supply(elsewhere, provider);
        ProvisionedSchemes.Bindings[own] = (tenant, true);
        ProvisionedSchemes.Bindings[elsewhere] = (TenantKey(), true);
        await using var app = await HostAsync(db, m => Codes(m
            .ExternalLogins(name => new ReadTenantScheme(name), (SuppliedProvider p) => Bound(Scheme(p)))
            .Provisions(first => new ProvisionMember(first.Partition, first.Subject, first.ProviderKey))), services: Reaching(keys, provider));

        OfferedScheme? owned, moved;
        await using (var scope = app.Services.CreateAsyncScope())
        {
            var schemes = scope.ServiceProvider.GetRequiredService<ExternalSchemes>();
            (owned, moved) = (await schemes.FindAsync(own, Ct), await schemes.FindAsync(elsewhere, Ct));
        }

        Assert.NotNull(owned);
        Assert.Null(moved);
    }

    [Fact]
    public async Task A_tenant_named_secret_in_a_table_every_scope_shares_is_sent_nowhere()
    {
        var db = await DatabaseAsync();
        await SignOnTableAsync(db);
        var (provider, tenant, id, keys) = (Provider(), TenantKey(), Guid.NewGuid(), Keys());
        var name = Levee.SchemeName.Of(tenant, id);
        Supply(name, provider, confidential: true);
        await using var app = await HostAsync(db, TenantNamed, context: SignOnContext, services: Reaching(keys, provider));
        await KeepInAsync(app, tenant, id, provider.Authority, "the-tenants");
        // Where any tenant's name would read every tenant's row.
        await PostgresFixture.ExecuteOnAsync(db.Owner, $"drop policy levee_scope on {SignOnDb.Table};" + LeveeSchema.Shared(SignOnDb.Table));

        using var landed = await CalledBackFromAsync(app, provider, name);

        Assert.Contains("didn't finish", await TextAsync(landed), StringComparison.Ordinal);
        Assert.Empty(provider.Secrets);
    }

    [Fact]
    public async Task A_name_whose_partition_its_owner_column_only_compares_equal_to_opens_nothing()
    {
        var db = await DatabaseAsync();
        await SignOnTableAsync(db);
        var (provider, id, keys) = (Provider(), Guid.NewGuid(), Keys());
        var (own, alias) = (Levee.SchemeName.Of("1", id), Levee.SchemeName.Of("01", id));
        Supply(own, provider, confidential: true);
        Supply(alias, provider, confidential: true);
        await using var app = await HostAsync(db, TenantNamed, context: SignOnContext, services: Reaching(keys, provider));
        await KeepInAsync(app, "1", id, provider.Authority, "tenant-ones");
        // An integer owner: its policy compares the scope as an integer, where "01" is 1.
        await PostgresFixture.ExecuteOnAsync(db.Owner, $"""
            drop policy levee_scope on {SignOnDb.Table};
            alter table {SignOnDb.Table} alter column tenant type integer using tenant::integer;
            {LeveeSchema.Isolation(SignOnDb.Table, "tenant", "integer")}
            """);

        using var fromAlias = await CalledBackFromAsync(app, provider, alias);
        using var fromOwn = await CalledBackFromAsync(app, provider, own);

        Assert.Contains("didn't finish", await TextAsync(fromAlias), StringComparison.Ordinal);
        Assert.DoesNotContain("didn't finish", await TextAsync(fromOwn), StringComparison.Ordinal);
        Assert.Equal(["tenant-ones"], provider.Secrets);
    }

    [Fact]
    public async Task A_name_whose_partition_its_owner_columns_collation_only_compares_equal_to_opens_nothing()
    {
        var db = await DatabaseAsync();
        await SignOnTableAsync(db);
        var (provider, id, keys, tenant) = (Provider(), Guid.NewGuid(), Keys(), TenantKey());
        var (own, alias) = (Levee.SchemeName.Of(tenant, id), Levee.SchemeName.Of(tenant[..4] + "-" + tenant[4..], id));
        Supply(own, provider, confidential: true);
        Supply(alias, provider, confidential: true);
        await using var app = await HostAsync(db, TenantNamed, context: SignOnContext, services: Reaching(keys, provider));
        await KeepInAsync(app, tenant, id, provider.Authority, "the-tenants");
        // A collation ignoring punctuation: its policy finds the row for either spelling.
        await PostgresFixture.ExecuteOnAsync(db.Owner, $"""
            create collation if not exists levee_test_loose (provider = icu, locale = 'und-u-ka-shifted', deterministic = false);
            drop policy levee_scope on {SignOnDb.Table};
            alter table {SignOnDb.Table} alter column tenant type text collate levee_test_loose;
            {LeveeSchema.Isolation(SignOnDb.Table, "tenant")}
            """);

        using var fromAlias = await CalledBackFromAsync(app, provider, alias);
        using var fromOwn = await CalledBackFromAsync(app, provider, own);

        Assert.Contains("didn't finish", await TextAsync(fromAlias), StringComparison.Ordinal);
        Assert.DoesNotContain("didn't finish", await TextAsync(fromOwn), StringComparison.Ordinal);
        Assert.Equal(["the-tenants"], provider.Secrets);
    }

    [Fact]
    public async Task A_tenant_named_provisioning_is_judged_by_its_partitions_trust_alone_and_written_once_that_read_is_held_there()
    {
        var db = await DatabaseAsync();
        var (provider, keys, subject, partition) = (Provider(), Keys(), Guid.NewGuid().ToString("N"), TenantKey());
        var name = Levee.SchemeName.Of(partition, Guid.NewGuid());
        Supply(name, provider);
        ProvisionedSchemes.Bindings[name] = (partition, true);
        var domain = ProvisionedSchemes.Domains[name] = Domain();
        SuppliedTrust.Domains[name] = [domain];
        // Its trust read made for "sso:<name>", no tenant's scope, until the app's fixed.
        TenantSchemes.Misread[name] = true;
        await using var app = await HostAsync(db, m => Codes(m
            .ExternalLogins(n => new ReadTenantScheme(n), (SuppliedProvider p) => Bound(Scheme(p)))
            .EmailVouchedBy(SaidByItsIssuer, (scheme, address) => new TrustTenantDomain(scheme, DomainOf(address)))
            .Provisions(first => new ProvisionMember(first.Partition, first.Subject, first.ProviderKey))), services: Reaching(keys, provider));
        await FoundedAsync(app, partition);

        var misread = await SignInWithAsync(app, provider, name, subject, At(name, subject));
        var account = (await HolderOfAsync(app, name, subject))!;
        await SettledAsync(db, account);
        await SweepAsync(app);
        var unwritten = Effects(partition, account);
        var asked = SuppliedTrust.Asked.Any(a => a.Scheme == name);
        TenantSchemes.Misread.TryRemove(name, out _);
        await SweepAsync(app);
        await SweepAsync(app);

        Assert.Contains("Your sign-in couldn't be finished just now", misread.Page, StringComparison.Ordinal);
        Assert.Equal(0, unwritten);
        Assert.False(asked);
        Assert.Equal(1, Effects(partition, account));
        Assert.Contains(SuppliedTrust.Asked, a => a == (name, domain, partition, SignInCaller.Subject));
        Assert.Equal((true, false), await RecordAsync(db, account, name));
    }

    [Fact]
    public async Task A_tenant_named_logins_trust_is_read_in_its_partition_alone()
    {
        var db = await DatabaseAsync();
        var (provider, keys, domain) = (Provider(), Keys(), Domain());
        var (tenant, misread) = (TenantKey(), TenantKey());
        var (name, other) = (Levee.SchemeName.Of(tenant, Guid.NewGuid()), Levee.SchemeName.Of(misread, Guid.NewGuid()));
        Supply(name, provider);
        Supply(other, provider);
        SuppliedTrust.Domains[name] = [domain];
        SuppliedTrust.Domains[other] = [domain];
        // In its partition for one name; "sso:<name>" for the other, as a trust read made for no tenant's scope would be.
        TenantSchemes.Misread[other] = true;
        await using var app = await HostAsync(db, m => TenantNamed(m.EmailVouchedBy(SaidVerified, (scheme, address) => new TrustTenantDomain(scheme, DomainOf(address)))),
            services: Reaching(keys, provider));
        var (kim, lee) = (Mailbox(domain), Mailbox(domain));

        var kims = await SignedUpAsync(app, provider, name, Guid.NewGuid().ToString("N"), kim);
        var lees = await SignedUpAsync(app, provider, other, Guid.NewGuid().ToString("N"), lee);

        var only = Assert.Single(await MineAsync(app, kims));
        Assert.Equal((kim, AddressVerification.Vouched), (only.Address, only.Verification));
        Assert.Contains(SuppliedTrust.Asked, a => a == (name, domain, tenant, SignInCaller.Subject));
        Assert.Empty(await MineAsync(app, lees));
        Assert.DoesNotContain(SuppliedTrust.Asked, a => a.Scheme == other);
    }
}

public static class TenantSchemes
{
    public static readonly ConcurrentQueue<(string Name, string? Scope)> Ran = new();

    /// <summary>The scheme a delegating read reads through, by the name it was asked.</summary>
    public static readonly ConcurrentDictionary<string, string> Delegated = new();

    /// <summary>The scope a kept scheme read's handler reads, by the name it was asked.</summary>
    public static readonly ConcurrentDictionary<string, string> Reaches = new();

    /// <summary>Each name a kept scheme read's handler ran for.</summary>
    public static readonly ConcurrentQueue<string> Kept = new();

    /// <summary>Schemes whose trust read is made for another scope than the partition their name says.</summary>
    public static readonly ConcurrentDictionary<string, bool> Misread = new();
}

/// <summary>A tenant's provider read in the partition its scheme's name says.</summary>
[Operation("identity.tenant_scheme", "sign-in", Internal = true)]
public sealed record ReadTenantScheme(string Name) : IOperation<SuppliedProvider?>, IScopedOperation
{
    string IScopedOperation.ScopeKey => SchemeName.PartitionOf(Name) ?? "";
}

internal sealed class ReadTenantSchemeHandler : IOperationHandler<ReadTenantScheme, SuppliedProvider?>
{
    public Task<Result<SuppliedProvider?>> HandleAsync(ReadTenantScheme operation, OperationContext context, CancellationToken ct)
    {
        TenantSchemes.Ran.Enqueue((operation.Name, context.Scope.Key));
        return Task.FromResult<Result<SuppliedProvider?>>(SuppliedSchemes.Answers.GetValueOrDefault(operation.Name));
    }
}

/// <summary>A tenant's provider read in no scope at all, whatever its name says: the app's read gone wrong.</summary>
[Operation("identity.scopeless_scheme", "sign-in", Internal = true)]
public sealed record ReadScopelessScheme(string Name) : IOperation<SuppliedProvider?>, IScopedOperation
{
    string IScopedOperation.ScopeKey => "";
}

internal sealed class ReadScopelessSchemeHandler : IOperationHandler<ReadScopelessScheme, SuppliedProvider?>
{
    public Task<Result<SuppliedProvider?>> HandleAsync(ReadScopelessScheme operation, OperationContext context, CancellationToken ct) =>
        Task.FromResult<Result<SuppliedProvider?>>(SuppliedSchemes.Answers.GetValueOrDefault(operation.Name));
}

/// <summary>A provider read in a scope of its own, through a tenant's read its handler sends, whose answer it passes on.</summary>
[Operation("identity.forwarding_scheme", "sign-in", Internal = true)]
public sealed record ReadForwardingScheme(string Name) : IOperation<SuppliedProvider?>, IScopedOperation
{
    string IScopedOperation.ScopeKey => "sso:" + Name;
}

internal sealed class ReadForwardingSchemeHandler(Dispatcher dispatcher) : IOperationHandler<ReadForwardingScheme, SuppliedProvider?>
{
    public async Task<Result<SuppliedProvider?>> HandleAsync(ReadForwardingScheme operation, OperationContext context, CancellationToken ct) =>
        await dispatcher.SendAsync(new ReadTenantScheme(operation.Name), context.Principal, ct);
}

/// <summary>A tenant's provider read through another read its handler sends, as a handler reaching another module's would.</summary>
[Operation("identity.delegating_scheme", "sign-in", Internal = true)]
public sealed record ReadDelegatingScheme(string Name) : IOperation<SuppliedProvider?>, IScopedOperation
{
    string IScopedOperation.ScopeKey => SchemeName.PartitionOf(Name) ?? "";
}

internal sealed class ReadDelegatingSchemeHandler(Dispatcher dispatcher) : IOperationHandler<ReadDelegatingScheme, SuppliedProvider?>
{
    public async Task<Result<SuppliedProvider?>> HandleAsync(ReadDelegatingScheme operation, OperationContext context, CancellationToken ct)
    {
        var through = await dispatcher.SendAsync(new ReadTenantScheme(TenantSchemes.Delegated[operation.Name]), context.Principal, ct);
        return through.IsSuccess ? SuppliedSchemes.Answers.GetValueOrDefault(operation.Name) : through.Error;
    }
}

/// <summary>Whether a tenant's provider vouches for a domain: read in the partition its scheme's name says.</summary>
[Operation("identity.tenant_trust", "sign-in", Internal = true)]
public sealed record TrustTenantDomain(string Scheme, string Domain) : IOperation<bool>, IScopedOperation
{
    string IScopedOperation.ScopeKey => TenantSchemes.Misread.ContainsKey(Scheme) ? "sso:" + Scheme : SchemeName.PartitionOf(Scheme) ?? "";
}

internal sealed class TrustTenantDomainHandler : IOperationHandler<TrustTenantDomain, bool>
{
    public Task<Result<bool>> HandleAsync(TrustTenantDomain operation, OperationContext context, CancellationToken ct)
    {
        SuppliedTrust.Asked.Enqueue((operation.Scheme, operation.Domain, context.Scope.Key, (context.Principal as SystemPrincipal)?.Subject));
        return Task.FromResult<Result<bool>>(SuppliedTrust.Trusts(operation.Scheme, operation.Domain));
    }
}

/// <summary>A tenant's provider read through a kept read its handler sends.</summary>
[Operation("identity.kept_through_scheme", "sign-in", Internal = true)]
public sealed record ReadThroughKeptScheme(string Name) : IOperation<SuppliedProvider?>, IScopedOperation
{
    string IScopedOperation.ScopeKey => SchemeName.PartitionOf(Name) ?? "";
}

internal sealed class ReadThroughKeptSchemeHandler(Dispatcher dispatcher) : IOperationHandler<ReadThroughKeptScheme, SuppliedProvider?>
{
    public async Task<Result<SuppliedProvider?>> HandleAsync(ReadThroughKeptScheme operation, OperationContext context, CancellationToken ct)
    {
        var through = await dispatcher.SendAsync(new KeptTenantScheme(operation.Name), context.Principal, ct);
        return through.IsSuccess ? SuppliedSchemes.Answers.GetValueOrDefault(operation.Name) : through.Error;
    }
}

/// <summary>A kept read in a scheme name's partition whose handler reads the scope <see cref="TenantSchemes.Reaches"/> says.</summary>
[Operation("identity.kept_tenant_scheme", "sign-in", Internal = true)]
[Cached(Seconds = 60)]
public sealed record KeptTenantScheme(string Name) : IOperation<string>, IScopedOperation
{
    string IScopedOperation.ScopeKey => SchemeName.PartitionOf(Name) ?? "";
}

internal sealed class KeptTenantSchemeHandler(Dispatcher dispatcher) : IOperationHandler<KeptTenantScheme, string>
{
    public async Task<Result<string>> HandleAsync(KeptTenantScheme operation, OperationContext context, CancellationToken ct)
    {
        TenantSchemes.Kept.Enqueue(operation.Name);
        var read = await dispatcher.SendAsync(new ReadInScope(TenantSchemes.Reaches[operation.Name]), context.Principal, ct);
        return read.IsSuccess ? operation.Name : read.Error;
    }
}

/// <summary>A read in the scope its input names.</summary>
[Operation("identity.read_in_scope", "sign-in", Internal = true)]
public sealed record ReadInScope(string Scope) : IOperation<string>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Scope;
}

internal sealed class ReadInScopeHandler : IOperationHandler<ReadInScope, string>
{
    public Task<Result<string>> HandleAsync(ReadInScope operation, OperationContext context, CancellationToken ct) =>
        Task.FromResult<Result<string>>(context.Scope.Key ?? "");
}
