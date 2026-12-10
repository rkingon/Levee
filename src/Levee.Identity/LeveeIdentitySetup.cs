using System.Text.Json;
using Levee.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using OpenIddict.Abstractions;
using static OpenIddict.Abstractions.OpenIddictConstants;

namespace Levee.Identity;

/// <summary>
/// Sign-in's owner work, run by a Tool every deploy: the libraries' tables, migrated as Levee ships them, the identity role's
/// grants, and the clients the provider issues tokens to. Each is safe to run again. A Tool's alone (LEVEE018).
/// </summary>
[Brief("Signing people in, in production (a password, a passkey, an external login)",
    Shape = "In the Tool, as the owner, every deploy: LeveeIdentitySetup.MigrateAsync(owner, ct); Grants(\"identity\") after LeveeSchema.Roles(app, jobs, \"identity\"); WebClientAsync, ScopedClientAsync, PlatformClientAsync or NativeClientAsync per client (guests attested by the Host's IGuestAttestation).",
    Index = "`LeveeIdentitySetup` in the Tool",
    Doc = "docs/sign-in.md#You write")]
public static class LeveeIdentitySetup
{
    /// <summary>The tables Identity and OpenIddict keep, made or brought up to this release's, in the <c>identity</c> schema.</summary>
    public static async Task MigrateAsync(NpgsqlDataSource owner, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(owner);
        await using (var users = Users(owner))
        {
            await users.Database.MigrateAsync(ct);
        }
        await using var server = Server(owner);
        await server.Database.MigrateAsync(ct);
    }

    /// <summary>
    /// What the identity role may reach: the stores' tables and nothing else, never their migrations' history; reset to that
    /// list, so it's run every deploy, after <c>LeveeSchema.Roles</c> and the migrations. Refuses the app's role and the jobs role.
    /// </summary>
    public static string Grants(string role, string schema = "public") =>
        IdentitySchema.Grants(role, schema);

    /// <summary>
    /// A web that signs people in through the provider: the authorization code flow with PKCE, refresh tokens, and signing out,
    /// redirected to <paramref name="redirect"/> (its <c>/signin-oidc</c>) and <paramref name="signedOut"/> (its
    /// <c>/signout-callback-oidc</c>), the paths <c>AddLeveeSignIn</c> answers at. Made, or brought to these values.
    /// </summary>
    public static Task WebClientAsync(NpgsqlDataSource owner, string clientId, string secret, Uri redirect, Uri signedOut, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(redirect);
        ArgumentNullException.ThrowIfNull(signedOut);
        var client = Client(clientId, secret);
        client.RedirectUris.Add(redirect);
        client.PostLogoutRedirectUris.Add(signedOut);
        client.Permissions.UnionWith([
            Permissions.Endpoints.Authorization, Permissions.Endpoints.Token, Permissions.Endpoints.EndSession, Permissions.Endpoints.Revocation,
            Permissions.GrantTypes.AuthorizationCode, Permissions.GrantTypes.RefreshToken, Permissions.ResponseTypes.Code,
            Permissions.Scopes.Profile, Permissions.Prefixes.Scope + Scopes.OfflineAccess,
        ]);
        client.Requirements.Add(Requirements.Features.ProofKeyForCodeExchange);
        return SaveAsync(owner, client, ct);
    }

    /// <summary>
    /// A server's client bound to <paramref name="scopeKey"/> (a tenant's integration, one mode of it) and limited to
    /// <paramref name="access"/> (operations' access words): its token's caller is the app's <c>[SignedIn(Caller.Client)]</c>
    /// principal in that scope alone, refused every operation whose access it wasn't given. Made, or brought to these values.
    /// </summary>
    public static Task ScopedClientAsync(NpgsqlDataSource owner, string clientId, string secret, string scopeKey, IReadOnlyCollection<string> access,
        CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(scopeKey);
        var client = Server(clientId, secret, access);
        client.Properties[IdentityEndpoints.ScopeProperty] = JsonSerializer.SerializeToElement(scopeKey);
        return SaveAsync(owner, client, ct);
    }

    /// <summary>
    /// The platform's own server's client (a back-office service), limited to <paramref name="access"/>: its token's caller is
    /// the app's <c>[SignedIn(Caller.Platform)]</c> principal, granted what the access policy grants it among those words. Made,
    /// or brought to these values.
    /// </summary>
    public static Task PlatformClientAsync(NpgsqlDataSource owner, string clientId, string secret, IReadOnlyCollection<string> access, CancellationToken ct)
    {
        var client = Server(clientId, secret, access);
        client.Properties[IdentityEndpoints.PlatformProperty] = JsonSerializer.SerializeToElement(true);
        return SaveAsync(owner, client, ct);
    }

    /// <summary>
    /// A resource server that checks the tokens presented to it at the introspection endpoint (<c>connect/introspect</c>), any
    /// access token this Host issued; it gets no token of its own. Made, or brought to these values.
    /// </summary>
    public static Task ResourceServerAsync(NpgsqlDataSource owner, string clientId, string secret, CancellationToken ct)
    {
        var client = Client(clientId, secret);
        client.Permissions.Add(Permissions.Endpoints.Introspection);
        client.Properties[IdentityEndpoints.ResourceServerProperty] = JsonSerializer.SerializeToElement(true);
        return SaveAsync(owner, client, ct);
    }

    /// <summary>
    /// A device that signs a person in by the device authorization grant (a CLI, a TV): a public client, no secret, whose user
    /// approves it at <c>/Identity/Account/Device</c>, signed in as the app signs people in. Its token is the person's, kept
    /// going by refresh tokens, each revocable. <paramref name="displayName"/> is what the approval page names it. Made, or
    /// brought to these values.
    /// </summary>
    public static Task DeviceClientAsync(NpgsqlDataSource owner, string clientId, string displayName, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(clientId);
        ArgumentException.ThrowIfNullOrWhiteSpace(displayName);
        var client = new OpenIddictApplicationDescriptor
        {
            ClientId = clientId, DisplayName = displayName, ClientType = ClientTypes.Public, ConsentType = ConsentTypes.Explicit,
        };
        client.Permissions.UnionWith([
            Permissions.Endpoints.DeviceAuthorization, Permissions.Endpoints.Token, Permissions.Endpoints.Revocation,
            Permissions.GrantTypes.DeviceCode, Permissions.GrantTypes.RefreshToken, Permissions.Prefixes.Scope + Scopes.OfflineAccess,
        ]);
        return SaveAsync(owner, client, ct);
    }

    /// <summary>
    /// A native app (a phone's, a desktop's) that signs a person in through the system browser: a public client, no secret,
    /// the authorization code flow with PKCE and refresh tokens, sent back to <paramref name="redirect"/>, which the app owns: a
    /// claimed <c>https</c> link, or a private-use scheme named for a domain it holds (<c>com.example.app:/signed-in</c>, RFC
    /// 8252). With <paramref name="guests"/>, it may start a guest at the token endpoint with no browser, and carry that guest
    /// into its sign-in. <paramref name="displayName"/> is what the provider's pages name it. Made, or brought to these values.
    /// </summary>
    public static Task NativeClientAsync(NpgsqlDataSource owner, string clientId, string displayName, Uri redirect, bool guests, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(clientId);
        ArgumentException.ThrowIfNullOrWhiteSpace(displayName);
        ArgumentNullException.ThrowIfNull(redirect);
        if (!redirect.IsAbsoluteUri || redirect.Scheme != Uri.UriSchemeHttps && !redirect.Scheme.Contains('.', StringComparison.Ordinal))
        {
            throw new ArgumentException(
                "A native app's redirect is one it owns: a claimed https link, or a private-use scheme named for a domain it holds (com.example.app:/signed-in).",
                nameof(redirect));
        }
        var client = new OpenIddictApplicationDescriptor
        {
            ClientId = clientId, DisplayName = displayName, ClientType = ClientTypes.Public, ConsentType = ConsentTypes.Implicit,
        };
        client.RedirectUris.Add(redirect);
        client.Permissions.UnionWith([
            Permissions.Endpoints.Authorization, Permissions.Endpoints.Token, Permissions.Endpoints.Revocation,
            Permissions.GrantTypes.AuthorizationCode, Permissions.GrantTypes.RefreshToken, Permissions.ResponseTypes.Code,
            Permissions.Prefixes.Scope + Scopes.OfflineAccess,
        ]);
        if (guests)
        {
            client.Permissions.Add(Permissions.Prefixes.GrantType + IdentityEndpoints.GuestGrant);
        }
        client.Requirements.Add(Requirements.Features.ProofKeyForCodeExchange);
        return SaveAsync(owner, client, ct);
    }

    private static OpenIddictApplicationDescriptor Client(string clientId, string secret)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(clientId);
        ArgumentException.ThrowIfNullOrWhiteSpace(secret);
        return new() { ClientId = clientId, ClientSecret = secret, ClientType = ClientTypes.Confidential, ConsentType = ConsentTypes.Implicit };
    }

    // Its access words are its token's, each also a scope its token request may narrow it to.
    private static OpenIddictApplicationDescriptor Server(string clientId, string secret, IReadOnlyCollection<string> access)
    {
        ArgumentNullException.ThrowIfNull(access);
        if (access.Count == 0 || access.Any(a => string.IsNullOrWhiteSpace(a) || a.Any(char.IsWhiteSpace)))
        {
            throw new ArgumentException("A client is registered for one access word or more, each without spaces: an operation's access.", nameof(access));
        }
        var client = Client(clientId, secret);
        client.Permissions.UnionWith([Permissions.Endpoints.Token, Permissions.Endpoints.Revocation, Permissions.GrantTypes.ClientCredentials]);
        // Each word a token request's scope= may narrow it to.
        client.Permissions.UnionWith(RegisteredClientCopies.ScopePermissions(access));
        client.Properties[IdentityEndpoints.AccessProperty] = JsonSerializer.SerializeToElement(access.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray());
        return client;
    }

    // Through OpenIddict's own manager, which hashes the secret as it keeps it, on the owner's connection.
    private static async Task SaveAsync(NpgsqlDataSource owner, OpenIddictApplicationDescriptor client, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(owner);
        if (client.ClientId!.StartsWith(ClientText.AdoptedLead, StringComparison.Ordinal))
        {
            throw new ArgumentException(IdentitySetupChecks.ClientLed.Format(client.ClientId!, ClientText.AdoptedLead), nameof(client));
        }
        // Held until the save commits, as an adoption of the same id holds it, so the two never both find the id free.
        await using var held = await owner.OpenConnectionAsync(ct);
        await using var reservation = await held.BeginTransactionAsync(ct);
        await using (var hold = new NpgsqlCommand("select pg_advisory_xact_lock(hashtextextended($1, 0))", held, reservation))
        {
            hold.Parameters.Add(new NpgsqlParameter { Value = ClientText.Reservation(client.ClientId!) });
            await hold.ExecuteNonQueryAsync(ct);
        }
        if (await RegisteredAsync(held, reservation, client.ClientId!, ct))
        {
            throw new InvalidOperationException(IdentitySetupChecks.ClientRegistered.Format(client.ClientId!));
        }
        // On the reservation's own connection and transaction, so the save holds one connection, and commits with the reservation.
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDbContext<LeveeIdentityServerDb>(o => o.UseNpgsql(held).UseOpenIddict());
        services.AddOpenIddict().AddCore(o => o.UseEntityFrameworkCore().UseDbContext<LeveeIdentityServerDb>());
        await using var provider = services.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<LeveeIdentityServerDb>().Database.UseTransactionAsync(reservation, ct);
        var applications = scope.ServiceProvider.GetRequiredService<IOpenIddictApplicationManager>();
        if (await applications.FindByClientIdAsync(client.ClientId!, ct) is { } found)
        {
            var properties = await applications.GetPropertiesAsync(found, ct);
            if (RegisteredClientUnit.CopyOf(properties) is not null)
            {
                throw new InvalidOperationException(IdentitySetupChecks.ClientRegistered.Format(client.ClientId!));
            }
            if (ThirdParty.Kind(properties) is { } kind)
            {
                throw new InvalidOperationException($"The client id {client.ClientId} is a third-party client's ({kind}); register the Tool's client under an id of its own.");
            }
            await applications.UpdateAsync(found, client, ct);
        }
        else
        {
            await applications.CreateAsync(client, ct);
        }
        await reservation.CommitAsync(ct);
    }

    // Whether a registered client's row holds the id, revoked or not, in whichever schema Levee's objects are: before its first
    // token a row has no copy here to find, and an id it has held is its for good.
    private static async Task<bool> RegisteredAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, string clientId, CancellationToken ct)
    {
        var tables = new List<string>();
        await using (var find = new NpgsqlCommand($"""
            select format('%I.%I', n.nspname, c.relname) from pg_catalog.pg_class c join pg_catalog.pg_namespace n on n.oid = c.relnamespace
            where c.relname = '{LeveeSchema.RegisteredClientTable}' and c.relkind = 'r'
            """, connection, transaction))
        await using (var reader = await find.ExecuteReaderAsync(ct))
        {
            while (await reader.ReadAsync(ct))
            {
                tables.Add(reader.GetString(0));
            }
        }
        foreach (var table in tables)
        {
            await using var registered = new NpgsqlCommand($"select exists (select from {table} where client_id = $1)", connection, transaction);
            registered.Parameters.Add(new NpgsqlParameter { Value = clientId });
            if (await registered.ExecuteScalarAsync(ct) is true)
            {
                return true;
            }
        }
        return false;
    }

    internal static LeveeUsersDb Users(NpgsqlDataSource owner)
    {
        var options = new DbContextOptionsBuilder<LeveeUsersDb>();
        Stores.Users(options, owner);
        options.UseApplicationServiceProvider(Stores.Versioned);
        return new LeveeUsersDb(options.Options);
    }

    private static LeveeIdentityServerDb Server(NpgsqlDataSource owner)
    {
        var options = new DbContextOptionsBuilder<LeveeIdentityServerDb>();
        Stores.Server(options, owner);
        return new LeveeIdentityServerDb(options.Options);
    }
}

internal static class IdentitySetupChecks
{
    public static readonly RunTimeCheck ClientLed = new("Security",
        "The Tool registered the client {0}, whose id leads '{1}', which is Levee's own (an adopted client's subject), so a token "
        + "issued to it could be taken for one of theirs. Fix: give the Tool's client an id of its own, <YourClientId>.");

    public static readonly RunTimeCheck ClientRegistered = new("Security",
        "The Tool registered the client {0}, and a registered client's row holds it (IRegisteredClients, or LeveeOwner.AdoptClientAsync), so its row, not the Tool, holds it. "
        + "Fix: give the Tool's client an id of its own, <YourClientId>.");
}
