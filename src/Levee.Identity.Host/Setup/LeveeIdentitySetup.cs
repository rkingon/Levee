using System.Text.Json;
using Levee.EntityFrameworkCore;
using Microsoft.AspNetCore.Identity;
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
    Shape = "In the Tool, as the owner, every deploy: LeveeIdentitySetup.CheckUpgradeAsync(owner, ct) before any migration (the app's first); LeveeIdentitySetup.MigrateAsync(owner, ct); Grants(\"identity\") after LeveeSchema.Roles(app, jobs, \"identity\"); WebClientAsync (guests: true for a web that starts guests server-to-server; firstParty: true for the app's own web, which signs people in from its own pages), ScopedClientAsync, PlatformClientAsync or NativeClientAsync per client (guests attested by the Host's IGuestAttestation; a first-party native app's every step by its IFirstPartyAttestation).",
    Index = "`LeveeIdentitySetup` in the Tool",
    Doc = "docs/sign-in.md#You write")]
public static class LeveeIdentitySetup
{
    /// <summary>
    /// Refuses, before anything is migrated, an upgrade this release can't finish: run first in the Tool, ahead of the app's own
    /// migrations, so a refusal leaves every schema as the running release has it. A fresh install passes. Throws
    /// <see cref="InvalidOperationException"/>, its message the fix.
    /// </summary>
    public static async Task CheckUpgradeAsync(NpgsqlDataSource owner, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(owner);
        await using (var installed = owner.CreateCommand("select to_regclass('identity.levee_guests') is not null"))
        {
            if (await installed.ExecuteScalarAsync(ct) is not true)
            {
                return;
            }
        }
        await using var command = owner.CreateCommand("""
            select string_agg(subject, ', ' order by decided_at) from identity.levee_guests
            where member is not null and promoted_at is null and deleted_at is null
            """);
        if (await command.ExecuteScalarAsync(ct) is string unfinished)
        {
            throw new InvalidOperationException(IdentityChecks.UnfinishedMerges.Format(unfinished));
        }
    }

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
    public static Task WebClientAsync(NpgsqlDataSource owner, string clientId, string secret, Uri redirect, Uri signedOut, CancellationToken ct) =>
        WebClientAsync(owner, clientId, secret, redirect, signedOut, guests: false, ct);

    /// <summary>
    /// A web that signs people in through the provider, as the overload without <paramref name="guests"/> registers one; with
    /// <paramref name="guests"/>, it may also start a visitor's guest server-to-server (<c>SignInAsGuestAsync</c>), counted by
    /// the visitor's address it asserts, and merge that guest into whoever signs in on its session. Made, or brought to these values.
    /// </summary>
    public static Task WebClientAsync(NpgsqlDataSource owner, string clientId, string secret, Uri redirect, Uri signedOut, bool guests, CancellationToken ct) =>
        WebClientAsync(owner, clientId, secret, redirect, signedOut, guests, firstParty: false, ct);

    /// <summary>
    /// A web, as the overload without <paramref name="firstParty"/> registers one; with <paramref name="firstParty"/>, the app's
    /// own web, which may also sign people in from its own pages, server to server (<c>SendSignInCodeAsync</c>,
    /// <c>VerifySignInCodeAsync</c>, <c>SignInWithProofAsync</c>): it sends a code to an address its visitor typed, checks
    /// the code they typed back, and redeems that verification for their sign-in, never through the provider's pages. Only a client
    /// registered so reaches those endpoints; a third party's never is. Made, or brought to these values.
    /// </summary>
    public static Task WebClientAsync(NpgsqlDataSource owner, string clientId, string secret, Uri redirect, Uri signedOut, bool guests, bool firstParty,
        CancellationToken ct)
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
        if (guests)
        {
            client.Permissions.Add(Permissions.Prefixes.GrantType + IdentityEndpoints.GuestGrant);
        }
        if (firstParty)
        {
            client.Permissions.Add(Permissions.Prefixes.GrantType + FirstPartyClients.Grant);
        }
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
    public static Task NativeClientAsync(NpgsqlDataSource owner, string clientId, string displayName, Uri redirect, bool guests, CancellationToken ct) =>
        NativeClientAsync(owner, clientId, displayName, redirect, guests, firstParty: false, ct);

    /// <summary>
    /// A native app, as the overload without <paramref name="firstParty"/> registers one; with <paramref name="firstParty"/>, the
    /// app's own, which may also sign a person in from its own screens with no browser: a code sent, checked and redeemed at the
    /// challenge and token endpoints, each step attested by the Host's <c>IFirstPartyAttestation</c>, which a public client can't
    /// go without. Made, or brought to these values.
    /// </summary>
    public static Task NativeClientAsync(NpgsqlDataSource owner, string clientId, string displayName, Uri redirect, bool guests, bool firstParty,
        CancellationToken ct)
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
        if (firstParty)
        {
            client.Permissions.Add(Permissions.Prefixes.GrantType + FirstPartyClients.Grant);
        }
        client.Requirements.Add(Requirements.Features.ProofKeyForCodeExchange);
        return SaveAsync(owner, client, ct);
    }

    /// <summary>
    /// The subject of the person holding <paramref name="address"/> confirmed, made with nothing but it where no one does: a seed's
    /// persona, who then signs in as any person does, by a code to that address, so long as the Host declares that code method
    /// (<c>EmailCodes</c> for an email, <c>SmsCodes</c> for a phone number). The address's form is its method: an <c>@</c> makes it
    /// an email, otherwise it's a phone number of <c>+</c>, digits and the punctuation people write one with. Kept as sign-in keeps
    /// it, so the same person answers however it's written, and safe to run again, beside live sign-in and other Tools: it's
    /// claimed as sign-in claims an address.
    /// </summary>
    public static async Task<string> PersonAsync(NpgsqlDataSource owner, string address, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(owner);
        if (Addresses.Classify(address) is not var (channel, held))
        {
            throw new ArgumentException(IdentitySetupChecks.NoAddress.Format(), nameof(address));
        }
        for (var attempt = 0; ; attempt++)
        {
            await using var connection = await owner.OpenConnectionAsync(ct);
            await using var transaction = await connection.BeginTransactionAsync(ct);
            var services = new ServiceCollection();
            services.AddLogging();
            services.AddDbContext<LeveeUsersDb>(o => o.UseNpgsql(connection));
            services.AddIdentityCore<IdentityUser>(o =>
                {
                    o.Lockout.AllowedForNewUsers = true;
                    o.User.RequireUniqueEmail = false;
                    o.Stores.SchemaVersion = IdentitySchemaVersions.Version3;
                })
                .AddEntityFrameworkStores<LeveeUsersDb>();
            await using var provider = services.BuildServiceProvider();
            await using var scope = provider.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<LeveeUsersDb>().Database.UseTransactionAsync(transaction, ct);
            var users = scope.ServiceProvider.GetRequiredService<UserManager<IdentityUser>>();
            var claim = await AddressClaim.TakeAsync(connection, transaction, users.KeyNormalizer, channel, held, ct);
            if (await claim.HolderAsync(except: null, ct) is { } holder)
            {
                // An account ended that still holds it (or gone as it's read, its finisher run meanwhile) is finished first, then
                // the address claimed again, for a new one.
                if (await claim.EndedAsync(holder, ct) || await users.FindByIdAsync(holder) is null)
                {
                    if (attempt > 1)
                    {
                        throw new InvalidOperationException(IdentitySetupChecks.AddressEnding.Format(holder));
                    }
                    await transaction.RollbackAsync(ct);
                    await AccountFinisher.FinishAsync(connection, holder, ct);
                    continue;
                }
                if (await users.FindByIdAsync(holder) is not { } found || !Accounts.HeldAs(found, channel, held))
                {
                    throw new InvalidOperationException(IdentitySetupChecks.AddressHeldAs.Format());
                }
                // A guest 0.14 confirmed the address on and stopped before it was the person's: no one signs into it.
                await using (var guest = new NpgsqlCommand(
                    "select exists (select from identity.levee_guests where subject = $1 and (promoted_at is null or deleted_at is not null))", connection, transaction))
                {
                    guest.Parameters.Add(new() { Value = holder });
                    if ((bool)(await guest.ExecuteScalarAsync(ct))!)
                    {
                        throw new InvalidOperationException(IdentitySetupChecks.AddressHeldByGuest.Format(holder));
                    }
                }
                await transaction.CommitAsync(ct);
                return holder;
            }
            var person = new IdentityUser();
            person.UserName = person.Id;
            if (channel == CodeChannel.Email)
            {
                (person.Email, person.EmailConfirmed) = (held, true);
            }
            else
            {
                (person.PhoneNumber, person.PhoneNumberConfirmed) = (held, true);
            }
            try
            {
                var made = await users.CreateAsync(person);
                if (!made.Succeeded)
                {
                    throw new InvalidOperationException(string.Join(" ", made.Errors.Select(e => e.Description)));
                }
            }
            catch (DbUpdateException e) when (attempt == 0 && AddressClaim.Conflicted(e))
            {
                continue;
            }
            await transaction.CommitAsync(ct);
            return person.Id;
        }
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
        if (await LeveeOwner.RegisteredClientHolderAsync(reservation, client.ClientId!, besides: null, ct) is not null)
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
    public static readonly RunTimeCheck NoAddress = new("Security",
        "The Tool asked LeveeIdentitySetup.PersonAsync for the person holding an address that's neither an email nor a phone number (+ and 8 to 15 digits), which no code signs anyone in by. "
        + "Fix: seed an address sign-in sends a code to, \"<your-persona>@example.test\" or \"+<YourNumber>\", the Host declaring that code method (o.SignIn.EmailCodes(...) or SmsCodes(...)).");

    public static readonly RunTimeCheck AddressHeldAs = new("Security",
        "The Tool asked LeveeIdentitySetup.PersonAsync for the person holding an email another account holds spelled otherwise, which Identity compares as the same and a mail server may deliver to someone else. "
        + "Fix: seed the persona as the address that account holds, or a mailbox of its own, \"<your-persona>@example.test\".");

    public static readonly RunTimeCheck AddressHeldByGuest = new("Security",
        "The Tool asked LeveeIdentitySetup.PersonAsync for the person holding an address the guest {0} holds confirmed, its promotion in place left unfinished by 0.14, so no one signs into it. "
        + "Fix: settle that guest's promotion (its row in identity.levee_guests, an operator's), or seed the persona as another address, \"<your-persona>@example.test\".");

    public static readonly RunTimeCheck AddressEnding = new("Security",
        "The Tool asked LeveeIdentitySetup.PersonAsync for the person holding an address the account {0} still holds as it ends, its finisher not done after it was run. "
        + "Fix: run the Tool again once sign-in's sweep has finished that account's ending (select finished_at from identity.levee_account_endings where subject = '{0}' isn't null).");

    public static readonly RunTimeCheck ClientLed = new("Security",
        "The Tool registered the client {0}, whose id leads '{1}', which is Levee's own (an adopted client's subject), so a token "
        + "issued to it could be taken for one of theirs. Fix: give the Tool's client an id of its own, <YourClientId>.");

    public static readonly RunTimeCheck ClientRegistered = new("Security",
        "The Tool registered the client {0}, and a registered client's row holds it (IRegisteredClients, or LeveeOwner.AdoptClientAsync), so its row, not the Tool, holds it. "
        + "Fix: give the Tool's client an id of its own, <YourClientId>.");
}
