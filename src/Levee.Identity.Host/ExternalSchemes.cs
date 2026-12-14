using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Levee.Identity;

/// <summary>
/// A scheme a person may sign in with: one added at start (<see cref="Supplied"/> null), or one the app's source answered
/// (<see cref="SignInMethods.ExternalLogins{TScheme, TAnswer}(Func{string, TScheme}, Func{TAnswer, ExternalScheme})"/>), as it answered it for this request.
/// </summary>
internal sealed record OfferedScheme(string Name, string DisplayName, ExternalScheme? Supplied)
{
    /// <summary>The issuer a supplied scheme's tokens name, exactly as its authority was answered; null for one added at start.</summary>
    public string? Authority => Supplied?.Authority.OriginalString;

    /// <summary>The scope a confidential scheme's read ran in, which its secret's row is read in too; null for every other.</summary>
    public WorkScope? Scope { get; init; }
}

/// <summary>
/// Every scheme sign-in reaches, resolved by name: those added at start (the composition's own, never one added to the
/// registry later), then the app's source, asked once per request. A supplied name is one issuer's for good: bound when
/// its first login is attached, and resolved only while the source answers that issuer, so a name answered by another
/// provider signs no one into the first's accounts and counts as no way in. A name whose logins a scheme added at start
/// made is never the source's, and a bound one never again a scheme added at start's.
/// </summary>
internal sealed partial class ExternalSchemes(SignInMethods methods, IOptions<AuthenticationOptions> authentication, IAuthenticationSchemeProvider registry, Dispatcher dispatcher,
    LeveeUsersDb db, IHostEnvironment environment, TimeProvider time, ILogger<ExternalSchemes> log, SchemeSecretsKept? secrets = null)
{
    /// <summary>The external challenge's item naming the guest session the browser held as it began, "" for none.</summary>
    public const string GuestItem = "levee.guest_session";

    /// <summary>
    /// An external sign-in's challenge, carrying the guest session this browser holds as it begins: its callback, answered with
    /// no one at hand, moves that guest or none.
    /// </summary>
    public static async Task<AuthenticationProperties> CarryingAsync(SignInManager<IdentityUser> signIn, string scheme, string? back)
    {
        var properties = signIn.ConfigureExternalAuthenticationProperties(scheme, back);
        var cookie = await signIn.Context.AuthenticateAsync(IdentityConstants.ApplicationScheme);
        properties.Items[GuestItem] = cookie.Properties?.Items.TryGetValue(Accounts.Method, out var method) == true && method == Accounts.GuestMethod
            && cookie.Properties.Items.TryGetValue(Accounts.SignInId, out var session) && session is { Length: > 0 } ? session : "";
        return properties;
    }

    /// <summary>The ticket's property holding the authority a challenge was issued under, carried through the provider and the external cookie.</summary>
    public const string AuthorityItem = "levee.authority";

    private readonly Dictionary<string, OfferedScheme?> _resolved = new(StringComparer.Ordinal);

    [GeneratedRegex(@"^[a-z0-9][a-z0-9_-]{0,63}\z", RegexOptions.CultureInvariant)]
    private static partial Regex NameShape();

    private static bool Named(string? name) => name is not null && (NameShape().IsMatch(name) || SchemeName.PartitionOf(name) is not null);

    /// <summary>Those added at start, as the composition declared them: the registry may change later, this never does.</summary>
    private IEnumerable<AuthenticationSchemeBuilder> AtStart => authentication.Value.Schemes;

    /// <summary>The external scheme added at start under <paramref name="name"/> (Identity's mark: a display name), or null.</summary>
    private AuthenticationSchemeBuilder? StaticExternal(string name) =>
        AtStart.FirstOrDefault(s => s.Name == name && !string.IsNullOrEmpty(s.DisplayName));

    /// <summary>The scheme <paramref name="name"/> offers now: added at start, or the source's; null when neither is.</summary>
    public async Task<OfferedScheme?> FindAsync(string? name, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(name))
        {
            return null;
        }
        if (_resolved.TryGetValue(name, out var known))
        {
            return known;
        }
        OfferedScheme? resolved = null;
        if (StaticExternal(name) is { } added)
        {
            // A name bound to a supplied provider is that provider's for good, whatever a later composition adds under it; and
            // a handler taken out of the registry since is no way in.
            resolved = await BoundAsync(name, ct) is null && await registry.GetSchemeAsync(name) is not null ? new(added.Name, added.DisplayName!, null) : null;
        }
        else
        {
            resolved = await SuppliedNowAsync(name, ct);
        }
        _resolved[name] = resolved;
        return resolved;
    }

    /// <summary>
    /// The scheme the source answers for <paramref name="name"/> now, never this request's earlier answer, and kept for none
    /// of its handlers: what judges a supplied login's vouch, so a provider withdrawn or replaced vouches for nothing from the next read.
    /// </summary>
    public Task<OfferedScheme?> SuppliedNowAsync(string name, CancellationToken ct) =>
        methods.Source is { } source && Named(name) && !AtStart.Any(s => string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase))
            ? SuppliedAsync(source, name, ct)
            : Task.FromResult<OfferedScheme?>(null);

    /// <summary>The authority a proof's challenge was sent under, as the protected state carried it back; null for a scheme added at start.</summary>
    public static string? SentTo(ExternalLoginInfo info) =>
        info.AuthenticationProperties?.Items.TryGetValue(AuthorityItem, out var authority) == true ? authority : null;

    /// <summary>The source's answer for <paramref name="name"/> as this request resolved it, for its handler's options.</summary>
    public ExternalScheme? Resolved(string name) => _resolved.TryGetValue(name, out var offered) ? offered?.Supplied : null;

    /// <summary>The scheme <paramref name="name"/> resolved to for this request, its read's scope with it; null where it resolved to none.</summary>
    public OfferedScheme? Offered(string name) => _resolved.GetValueOrDefault(name);

    /// <summary>Those the Login and Logins pages list: added at start, then the source's listed names that resolve; no other.</summary>
    public async Task<IReadOnlyList<OfferedScheme>> ListedAsync(CancellationToken ct)
    {
        List<OfferedScheme> listed = [];
        foreach (var added in AtStart.Where(s => !string.IsNullOrEmpty(s.DisplayName)))
        {
            if (await FindAsync(added.Name, ct) is { } offered)
            {
                listed.Add(offered);
            }
        }
        if (methods.Source is not { List: { } list } source)
        {
            return listed;
        }
        var operation = list();
        var answered = await dispatcher.SendAsync(operation, SignInCaller.Principal, ct);
        if (operation.GetType() != source.Listed || !answered.IsSuccess)
        {
            LogUnlisted(log, source.Listed!.Name, answered.IsSuccess ? $"is made as {operation.GetType().Name}" : $"answered {answered.Error.Code}: {answered.Error.Message}");
            return listed;
        }
        foreach (var name in answered.Value.Distinct(StringComparer.Ordinal))
        {
            if (listed.All(s => s.Name != name) && await FindAsync(name, ct) is { Supplied: not null } offered)
            {
                listed.Add(offered);
            }
        }
        return listed;
    }

    /// <summary>
    /// The scheme a proof (an external cookie, a pending login) was made by, if it still offers it: added at start, the proof
    /// carrying no authority; or supplied, resolving now to the <paramref name="authority"/> its challenge was issued under.
    /// </summary>
    public async Task<OfferedScheme?> ProvedAsync(string provider, string? authority, CancellationToken ct)
    {
        if (await FindAsync(provider, ct) is not { } offered)
        {
            return null;
        }
        // A start scheme's proof carries no authority: one carrying a supplied provider's is that provider's, whatever has the name here.
        return offered.Authority == authority ? offered : null;
    }

    /// <summary>
    /// The account holding <paramref name="key"/>'s login of <paramref name="scheme"/>, in one statement with the name's owner:
    /// a supplied scheme's only under its own issuer's binding, one added at start's only while no supplied provider has the name.
    /// </summary>
    public Task<string?> HolderAsync(OfferedScheme scheme, string key, CancellationToken ct) => scheme.Authority is { } issuer
        ? db.Database.SqlQuery<string?>($"""
            select l."UserId" as "Value" from identity."AspNetUserLogins" l
            where l."LoginProvider" = {scheme.Name} and l."ProviderKey" = {key}
              and exists (select 1 from identity.levee_external_schemes s where s.name = {scheme.Name} and s.issuer = {issuer})
            """).FirstOrDefaultAsync(ct)
        : db.Database.SqlQuery<string?>($"""
            select l."UserId" as "Value" from identity."AspNetUserLogins" l
            where l."LoginProvider" = {scheme.Name} and l."ProviderKey" = {key}
              and not exists (select 1 from identity.levee_external_schemes s where s.name = {scheme.Name})
            """).FirstOrDefaultAsync(ct);

    /// <summary>
    /// Holds <paramref name="scheme"/>'s name for a login about to be added, in the caller's transaction, under a lock per name
    /// so two first logins on two replicas are taken in turn: false when the name is another's. A supplied scheme's is bound to
    /// its issuer here, unless another scheme's logins already hold the name; one added at start's holds while no supplied
    /// provider has it. <paramref name="key"/> is the login's own, which the caller adds after.
    /// </summary>
    public async Task<bool> HoldAsync(OfferedScheme scheme, string key, CancellationToken ct)
    {
        await db.Database.ExecuteSqlAsync($"select pg_advisory_xact_lock(hashtextextended('levee_external_scheme:' || {scheme.Name}, 0))", ct);
        if (scheme.Authority is not { } issuer)
        {
            return await BoundAsync(scheme.Name, ct) is null;
        }
        await db.Database.ExecuteSqlAsync($"""
            insert into identity.levee_external_schemes (name, issuer, bound_at)
            select {scheme.Name}, {issuer}, {time.GetUtcNow()}
            where not exists (select 1 from identity."AspNetUserLogins" l where l."LoginProvider" = {scheme.Name} and l."ProviderKey" <> {key})
            on conflict (name) do nothing
            """, ct);
        return await BoundAsync(scheme.Name, ct) == issuer;
    }

    private Task<string?> BoundAsync(string name, CancellationToken ct) =>
        db.Database.SqlQuery<string?>($"""select issuer as "Value" from identity.levee_external_schemes where name = {name}""").FirstOrDefaultAsync(ct);

    private async Task<OfferedScheme?> SuppliedAsync(SignInMethods.SchemeSource source, string name, CancellationToken ct)
    {
        Result<(ExternalScheme? Scheme, WorkScope Scope)> answered;
        bool scoped;
        try
        {
            // The app's factory too: one that parses the name refuses a name it can't, as a source answering none does.
            var read = source.Make(name);
            if (read.Operation.GetType() != source.Operation)
            {
                LogUnresolved(log, name, $"{source.Operation.Name} is made as {read.Operation.GetType().Name}");
                return null;
            }
            // Read in the partition the name says, so a name forged with another tenant's row id finds no row where a table
            // is isolated by it; a read the app makes for any other scope, or sends from its handler, is refused before it runs.
            (answered, scoped) = await read.SendAsync(dispatcher, SignInCaller.Principal, SchemeName.PartitionOf(name), ct);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            LogUnread(log, e, name, source.Operation.Name);
            return null;
        }
        if (!answered.IsSuccess)
        {
            // Whoever posted it chose the name: one saying no partition, made into a read whose own scope is the partition a
            // name says, is offered nowhere, never the app's read to fix. A scope missing further in is still the app's.
            if (answered.Error.Code == LeveeErrors.ScopeMissing && !scoped && SchemeName.PartitionOf(name) is null)
            {
                LogUnscoped(log, name, source.Operation.Name);
                return null;
            }
            LogUnresolved(log, name, $"{source.Operation.Name} answered {answered.Error.Code}: {answered.Error.Message}");
            return null;
        }
        if (answered.Value is not ({ } scheme, var ran))
        {
            return null;
        }
        if (Misshapen(scheme, name) is { } why)
        {
            LogMisshapen(log, name, source.Operation.Name, why);
            return null;
        }
        WorkScope? scope = null;
        if (scheme.Confidential)
        {
            // The secret's row is read where the scheme's own was, never across every scope.
            if (ran.Platform)
            {
                LogMisshapen(log, name, source.Operation.Name, "its read runs across every scope, where no one tenant's secret is");
                return null;
            }
            scope = ran with { ReadOnly = true };
        }
        var held = await db.Database.SqlQuery<Holding>($"""
            select (select issuer from identity.levee_external_schemes where name = {name}) as "Bound",
              exists (select 1 from identity."AspNetUserLogins" where "LoginProvider" = {name}) as "Used"
            """).SingleAsync(ct);
        var authority = scheme.Authority.OriginalString;
        if (held.Bound is { } bound ? bound != authority : held.Used)
        {
            LogRebound(log, name, held.Bound ?? "another scheme's logins", authority);
            return null;
        }
        return new(name, scheme.DisplayName, scheme) { Scope = scope };
    }

    private sealed record Holding(string? Bound, bool Used);

    private string? Misshapen(ExternalScheme scheme, string name)
    {
        if (scheme.Name != name)
        {
            return $"it answered the scheme {scheme.Name}";
        }
        if (string.IsNullOrWhiteSpace(scheme.DisplayName) || string.IsNullOrWhiteSpace(scheme.ClientId))
        {
            return "its display name or client id is empty";
        }
        if (scheme.Confidential && secrets is null)
        {
            return "it's Confidential, and no AddLeveeSchemeSecrets<TRoot, TCredential>(...) says where its secret is sealed";
        }
        if (scheme.Confidential && SchemeSecretsKept.Key(name) is null)
        {
            return "it's Confidential, and its name carries no row's key: SchemeName.Of's, or a Guid as \"D\" writes it";
        }
        if (scheme.Partition is not null && methods.Provisioning is null)
        {
            return "it's provisioned in a partition and o.SignIn.Provisions isn't declared";
        }
        if (scheme.Partition is { } provisioned && SchemeName.PartitionOf(name) is { } partition && provisioned != partition)
        {
            return $"it's provisioned in {provisioned}, and its name says the partition {partition}: a tenant's provider provisions in its own";
        }
        return Secure(scheme.Authority, environment) ? null : $"its authority {scheme.Authority} isn't an absolute https address";
    }

    /// <summary>An https address, with no query unless <paramref name="query"/>; or, in Development, http to this machine.</summary>
    public static bool Secure(Uri? address, IHostEnvironment environment, bool query = false) =>
        address is { IsAbsoluteUri: true } && (query || string.IsNullOrEmpty(address.Query)) && string.IsNullOrEmpty(address.Fragment) && string.IsNullOrEmpty(address.UserInfo)
        && (address.Scheme == Uri.UriSchemeHttps || environment.IsDevelopment() && address.Scheme == Uri.UriSchemeHttp && address.IsLoopback);

    [LoggerMessage(LogLevel.Error, "The external scheme {Name} wasn't resolved: {Why}. "
        + "Fix: answer it from the declared read, o.SignIn.ExternalLogins(name => new <YourReadScheme>(name), (<YourProvider> provider) => new ExternalScheme(<YourName>, <YourDisplayName>, new Uri(<YourIssuer>), <YourClientId>)), granted to the system principal \"levee.identity\".")]
    private static partial void LogUnresolved(ILogger logger, string name, string why);

    [LoggerMessage(LogLevel.Debug, "The external scheme {Name} isn't offered: its name says no partition, and {Operation} reads in the one a name says.")]
    private static partial void LogUnscoped(ILogger logger, string name, string operation);

    [LoggerMessage(LogLevel.Error, "The external scheme {Name} wasn't resolved: making {Operation} for it, sending it, or making the scheme from its answer, threw.")]
    private static partial void LogUnread(ILogger logger, Exception e, string name, string operation);

    [LoggerMessage(LogLevel.Error, "The external scheme {Name} wasn't resolved: {Operation}'s answer isn't a scheme, as {Why}. "
        + "Fix: make new ExternalScheme(name, <YourDisplayName>, new Uri(<YourIssuer>), <YourClientId>) for the name asked, a lower-case name of letters, digits, - and _, its issuer https; "
        + "a confidential one {{ Confidential = true }} named by its row's own Guid key, SchemeName.Of(<YourTenant>, <YourProviderId>) for a tenant's own row, its secret sealed where services.AddLeveeSchemeSecrets<<YourProviderRoot>, <YourClientCredential>>(r => r.<YourSecretColumn>, c => c.<YourIssuer>, c => c.<YourSecret>) names; or answer null for none.")]
    private static partial void LogMisshapen(ILogger logger, string name, string operation, string why);

    [LoggerMessage(LogLevel.Error, "The external scheme {Name} wasn't resolved: its logins are {Bound}'s, and the source answered {Authority}, so its people would sign into another provider's accounts. "
        + "Fix: a provider replaced, or one deleted and added again, takes a new name, its row's own id, never one a login was made under.")]
    private static partial void LogRebound(ILogger logger, string name, string bound, string authority);

    [LoggerMessage(LogLevel.Error, "The external schemes to list weren't read: {Operation} {Why}.")]
    private static partial void LogUnlisted(ILogger logger, string operation, string why);
}
