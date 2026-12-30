using Examples.Adapters;
using Levee;
using Levee.EntityFrameworkCore;
using Levee.Generated;
using Levee.Identity;
using Levee.Oxbow;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Examples.Tool;

/// <summary>The owner's work, before the app runs: the database's migrations, Oxbow's side, then each role's grants, every deploy.</summary>
public static class OwnerWork
{
    // begin-snippet: tool-owner-work
    // begin-snippet: tool-platform-access
    // The back office's access words: its own operations' (platform-admin), and every word the top role grants (owner's:
    // owner, member). A client grants and invites no role beyond its words (access.beyond_issuer), so without them it
    // couldn't make an organization's first owner. The access policy still lets it send only what it grants the back office.
    public static IReadOnlyCollection<string> PlatformAccess { get; } = ["platform-admin", "owner", "member"];
    // end-snippet

    /// <param name="owner">The schema owner's data source: the Tool runs as the owner, never the app's role.</param>
    /// <param name="app">The app's runtime role.</param>
    /// <param name="jobs">The role that works the queue.</param>
    /// <param name="identity">Sign-in's store's role.</param>
    /// <param name="drains">The drains' roles, each reading every scope's audit: the logins the Hosts' options declare for them, none where they declare no drain.</param>
    /// <param name="web">
    /// The web the identity provider signs people in for, registered as its client, its funnel starting guests server-to-server;
    /// null where none is set.
    /// </param>
    /// <param name="platform">The platform's own back office, registered as its client; null where none is set.</param>
    public static async Task RunAsync(NpgsqlDataSource owner, string app, string jobs, string identity, IReadOnlyList<string> drains, WebClient? web,
        PlatformClient? platform, string[] args, CancellationToken ct)
    {
        // A verb short of an argument would run every deploy step, then nothing of its own: refused before any runs.
        if (args is ["first-operator" or "first-member" or "persona" or "backfill-claims" or "adopt-clients", ..]
            and not (["first-operator", _] or ["first-member", _, _] or ["persona", _, _] or ["backfill-claims"] or ["adopt-clients", _]))
        {
            throw new ArgumentException($"'{string.Join(' ', args)}' isn't a verb of the Tool's: first-operator <subject>, first-member <tenant> <subject>, "
                + "persona <address> <tenant>, backfill-claims, adopt-clients <file>.", nameof(args));
        }
        // begin-snippet: tool-check-upgrade
        // Before anything is migrated: an upgrade this Levee release can't finish is refused while every schema is still the
        // running release's, so that release can go on running.
        await LeveeIdentitySetup.CheckUpgradeAsync(owner, ct);
        // end-snippet

        // The app's migrations, as the owner, then every step after on one connection of the owner's.
        using (LeveeOwner.Run())
        {
            await using var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(owner).Options);
            await db.Database.MigrateAsync(ct);
        }
        await using var connection = await owner.OpenConnectionAsync(ct);

        // begin-snippet: tool-fill-search
        // A searched table its migration left filling (one too large to fill in a migration's one transaction), filled a batch
        // at a time, each committed, so the running release's writes go on between them; then the words a contended delete left
        // dropped: nothing where every search is ready and clean.
        await using (var fill = new NpgsqlCommand(LeveeSchema.FillSearch(), connection))
        {
            fill.CommandTimeout = 0;
            await fill.ExecuteNonQueryAsync(ct);
        }
        // end-snippet

        // begin-snippet: tool-jobs-schema
        // Oxbow's tables, Levee's guard on them, the job table named for processes' keys, every deploy: installed the first
        // time, and after that Oxbow's migrations past the version installed, with Levee's guard brought up to this release.
        await using (var jobsSchema = new NpgsqlCommand(LeveeJobsSchema.Create(), connection))
        {
            await jobsSchema.ExecuteNonQueryAsync(ct);
        }
        // end-snippet

        // begin-snippet: tool-roles
        // The app's logins, made the first time and held every deploy to what the grants accept: no superuser, no bypassing
        // row-level security, no making roles or databases. Their passwords are the Tool's to set from its secrets.
        await using (var roles = new NpgsqlCommand(LeveeSchema.Roles([app, jobs, identity, .. drains]), connection))
        {
            await roles.ExecuteNonQueryAsync(ct);
        }
        // end-snippet

        // begin-snippet: tool-grants
        // The modules of Levee's own the app composes, installed the first time and brought up to their package's release after,
        // then Levee's grants, which reset the app's role to its allow-list with each module's functions, Oxbow's, which follow
        // them, and the drains' role's, which refuse the roles those name: in one transaction, so all hold or none. Each is the
        // Levee release's own definition, refreshed by upgrading the package, never a copy of what the tool once printed.
        await using (var grant = await connection.BeginTransactionAsync(ct))
        {
            await using var grants = new NpgsqlCommand($"""
                {LeveeSchema.Modules(LeveeComposition.Modules)}
                {LeveeSchema.Grants(app)}
                {LeveeJobsSchema.Grants(app, jobs)}
                {LeveeSchema.Drains(drains)}
                """, connection, grant);
            await grants.ExecuteNonQueryAsync(ct);
            await grant.CommitAsync(ct);
        }
        // end-snippet

        // begin-snippet: tool-identity
        // Sign-in's store, every deploy, after Levee's grants: Identity's and OpenIddict's tables as this Levee release ships them,
        // the identity role's grants (that schema, and nothing of the app's), the web the provider signs people in for (its
        // funnel's /try starts a guest, and its /start signs people in from its own pages), and the platform's back office,
        // limited to the access words it's registered for (PlatformAccess).
        await LeveeIdentitySetup.MigrateAsync(owner, ct);
        await using (var identityGrants = new NpgsqlCommand(LeveeIdentitySetup.Grants(identity), connection))
        {
            await identityGrants.ExecuteNonQueryAsync(ct);
        }
        if (web is not null)
        {
            await LeveeIdentitySetup.WebClientAsync(owner, web.ClientId, web.Secret, web.Redirect, web.SignedOut, guests: true, firstParty: true, ct);
        }
        if (platform is not null)
        {
            await LeveeIdentitySetup.PlatformClientAsync(owner, platform.ClientId, platform.Secret, PlatformAccess, ct);
        }
        // end-snippet

        // begin-snippet: tool-first-operator
        // The first operator, before any exists to add one through the platform: the owner's own write, in its own transaction.
        // Row-level security binds the owner too (Levee forces it), and only the platform writes the operators every scope
        // reads, so the transaction is held across scopes first. Only into an empty table, two runs at once taking turns:
        // every later operator is added through an operation, by an operator.
        if (args is ["first-operator", var subject])
        {
            await using var seed = await connection.BeginTransactionAsync(ct);
            await LeveeOwner.AcrossScopesAsync(seed, ct);
            await using (var turn = new NpgsqlCommand($"lock table {AppDbContext.OperatorsTable} in share row exclusive mode", connection, seed))
            {
                await turn.ExecuteNonQueryAsync(ct);
            }
            await using var insert = new NpgsqlCommand($"""
                insert into {AppDbContext.OperatorsTable} ("Id", "Subject", "AddedAt")
                  select gen_random_uuid(), $1, now() where not exists (select 1 from {AppDbContext.OperatorsTable})
                """, connection, seed) { Parameters = { new() { Value = subject } } };
            await insert.ExecuteNonQueryAsync(ct);
            await seed.CommitAsync(ct);
        }
        // end-snippet

        // begin-snippet: tool-first-member
        // A tenant the platform seeds, its first member, before anyone is there to grant one through an operation: the owner's
        // own transaction. A membership already there is kept, so a rerun never demotes anyone; a tenant with a member already,
        // or under a parent whose members it inherits, gets no owner here, judged under the partition's turn the grant takes:
        // every later member is an operation's.
        if (args is ["first-member", var tenant, var member])
        {
            await using var seed = await connection.BeginTransactionAsync(ct);
            if (await LeveeOwner.GrantMembershipAsync(seed, tenant, member, ["owner"], ct))
            {
                await using var held = new NpgsqlCommand("""
                    select (select count(*) from public.levee_membership where partition = $1) > 1
                      or exists (select 1 from public.levee_scope_parent where partition = $1)
                    """, connection, seed) { Parameters = { new() { Value = tenant } } };
                if ((bool)(await held.ExecuteScalarAsync(ct))!)
                {
                    throw new InvalidOperationException($"{tenant} has a member already, or its parent's: its next is granted through an operation.");
                }
            }
            await seed.CommitAsync(ct);
        }
        // end-snippet

        // begin-snippet: tool-persona
        // A persona a stage's people and tests sign in as: the person holding the address confirmed, made where no one does, the same
        // subject every run however the address is written. They sign in by a code to it, so the Host declares that code method
        // (SmsCodes for a phone number, EmailCodes for an email); a member of the tenant they'll use, granted as any seed is.
        if (args is ["persona", { } address, { } workspace])
        {
            var persona = await LeveeIdentitySetup.PersonAsync(owner, address, ct);
            await using var seed = await connection.BeginTransactionAsync(ct);
            await LeveeOwner.GrantMembershipAsync(seed, workspace, persona, ["member"], ct);
            await seed.CommitAsync(ct);
        }
        // end-snippet

        // begin-snippet: tool-claims-backfill
        // Before routing reads the claims: every text written before they were, its delivery's claim and its conversation's
        // route, once live writes already claim both. A claim made live since is kept, so a conversation begun during the
        // backfill stays where it began.
        if (args is ["backfill-claims"])
        {
            await using var backfill = await connection.BeginTransactionAsync(ct);
            await LeveeOwner.AcrossScopesAsync(backfill, ct);
            await using var texts = new NpgsqlCommand("select project, connection, event_id, line, phone from inbound_texts order by id", connection, backfill);
            List<(string Project, string Connection, string EventId, string Line, string Phone)> written = [];
            await using (var read = await texts.ExecuteReaderAsync(ct))
            {
                while (await read.ReadAsync(ct))
                {
                    written.Add((read.GetString(0), read.GetString(1), read.GetString(2), read.GetString(3), read.GetString(4)));
                }
            }
            foreach (var text in written)
            {
                await LeveeOwner.BackfillClaimAsync(backfill, ClaimKind.Dedup, $"event:{text.Connection}:{text.EventId}", text.Project, ct);
                await LeveeOwner.BackfillClaimAsync(backfill, ClaimKind.Route, $"conversation:{text.Line}:{text.Phone}", text.Project, ct);
            }
            await backfill.CommitAsync(ct);
        }
        // end-snippet

        // begin-snippet: tool-adopt-clients
        // Moving from another provider: each tenant's server keeps the client id and secret it already sends. Its secret's SHA-256
        // is all Levee keeps, so a rerun keeps each as it is, and a client its tenant revoked since stays revoked.
        if (args is ["adopt-clients", var exported])
        {
            await using var adopt = await connection.BeginTransactionAsync(ct);
            foreach (var line in await File.ReadAllLinesAsync(exported, ct))
            {
                // <row id>,<tenant's scope key>,<client id>,<hex SHA-256 of its secret>
                var (id, scope, clientId, hash) = line.Split(',') is [var i, var s, var c, var h] ? (Guid.Parse(i), s, c, Convert.FromHexString(h))
                    : throw new FormatException($"Not a client: {line}");
                await LeveeOwner.AdoptClientAsync(adopt, scope, id, clientId, hash, ["member"], ct);
            }
            await adopt.CommitAsync(ct);
        }
        // end-snippet
    }
    // end-snippet
}

/// <summary>A native app's client, for an app that ships one.</summary>
public static class NativeApp
{
    public static async Task RegisterAsync(NpgsqlDataSource owner, CancellationToken ct)
    {
        // begin-snippet: tool-web-guests
        // A web whose visitors become guests server-to-server: its client registered for the guest grant, the rest as any web's.
        await LeveeIdentitySetup.WebClientAsync(owner, "notes-web", "<from the deployment's secrets>", new Uri("https://notes.example.com/signin-oidc"),
            new Uri("https://notes.example.com/signout-callback-oidc"), guests: true, ct);
        // end-snippet
        // begin-snippet: tool-web-first-party
        // The app's own web, which also signs people in from its own pages, server to server: a code sent to the address its page
        // collected, checked, and redeemed for the person's session. A third party's client is never registered so.
        await LeveeIdentitySetup.WebClientAsync(owner, "notes-web", "<from the deployment's secrets>", new Uri("https://notes.example.com/signin-oidc"),
            new Uri("https://notes.example.com/signout-callback-oidc"), guests: true, firstParty: true, ct);
        // end-snippet
        // begin-snippet: tool-native-client
        // A native app: a public client, no secret, sent back to an address it owns; with guests, it starts one at the token endpoint.
        await LeveeIdentitySetup.NativeClientAsync(owner, "notes-app", "Notes", new Uri("com.example.notes:/signed-in"), guests: true, ct);
        // end-snippet
        // begin-snippet: tool-native-first-party
        // The app's own native app, signing in from its own screens with no browser: each step attested by the Host's IFirstPartyAttestation.
        await LeveeIdentitySetup.NativeClientAsync(owner, "notes-app", "Notes", new Uri("com.example.notes:/signed-in"), guests: true, firstParty: true, ct);
        // end-snippet
    }
}

/// <summary>A web's client at the identity provider: its id and secret, where it's sent back signed in, and signed out.</summary>
public sealed record WebClient(string ClientId, string Secret, Uri Redirect, Uri SignedOut);

/// <summary>The platform's own server's client at the identity provider: its id and secret.</summary>
public sealed record PlatformClient(string ClientId, string Secret);
