using System.Runtime.CompilerServices;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.DataProtection.KeyManagement;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Npgsql;
using NpgsqlTypes;

namespace Levee.EntityFrameworkCore;

/// <summary>
/// Connections' OAuth grants in Levee's schema, through its writers alone: each read, consent and refresh committed in a
/// transaction of its own beside the operation's (<see cref="IUnitOfWork.BesideAsync"/>), so the operation's rollback never
/// takes a code recorded as spent or a token the vendor rotated; a disconnect in the operation's own, with its write.
/// </summary>
internal sealed class PostgresOAuthGrantLedger : IOAuthGrantLedger
{
    public bool Durable => true;

    public async Task<OAuthGrantRow?> ReadAsync(OAuthGrantKey key, OperationContext call, CancellationToken ct) =>
        await BesideAsync(call, key.Provider, "* from levee_oauth_grant_read($1, $2, $3)", () => Key(call, key), async read =>
        {
            if (!await read.ReadAsync(ct))
            {
                return null;
            }
            return new OAuthGrantRow(read.GetInt64(0), read.GetInt64(1), State(read.GetString(2)), Bytes(read, 3), Interval(read, 4), read.GetBoolean(5));
        }, ct);

    public Task<long?> BeginConsentAsync(OAuthGrantKey key, byte[] codeDigest, OperationContext call, CancellationToken ct) =>
        BesideAsync(call, key.Provider, "levee_oauth_consent_begin($1, $2, $3, $4)", () => [.. Key(call, key), new() { Value = codeDigest }],
            async read => await read.ReadAsync(ct) && !read.IsDBNull(0) ? read.GetInt64(0) : (long?)null, ct);

    public Task<bool> EndConsentAsync(OAuthGrantKey key, long turn, OAuthSealedTokens tokens, OperationContext call, CancellationToken ct) =>
        BesideAsync(call, key.Provider, "levee_oauth_consent_end($1, $2, $3, $4, $5, $6, $7)",
            () => [.. Key(call, key), new() { Value = turn }, .. Tokens(tokens)], async read => await read.ReadAsync(ct) && read.GetBoolean(0), ct);

    public async Task<OAuthRefreshBegun> BeginRefreshAsync(OAuthGrantKey key, long generation, long issuance, TimeSpan lease, bool refused, OperationContext call,
        CancellationToken ct) =>
        await BesideAsync(call, key.Provider, "* from levee_oauth_refresh_begin($1, $2, $3, $4, $5, $6, $7)",
            () => [.. Key(call, key), new() { Value = generation }, new() { Value = issuance }, new() { Value = lease }, new() { Value = refused }], async read =>
            {
                await read.ReadAsync(ct);
                var found = read.GetString(0) switch
                {
                    "claimed" => OAuthRefreshFound.Claimed,
                    "newer" => OAuthRefreshFound.Newer,
                    "in_flight" => OAuthRefreshFound.InFlight,
                    "spent" => OAuthRefreshFound.Spent,
                    "changed" => OAuthRefreshFound.Changed,
                    "none" => OAuthRefreshFound.None,
                    var other => throw new InvalidOperationException($"levee_oauth_refresh_begin answered {other}, which isn't how a refresh is found."),
                };
                return new OAuthRefreshBegun(found, read.IsDBNull(1) ? null : read.GetGuid(1), Bytes(read, 2), read.GetInt64(3), read.GetInt64(4),
                    Bytes(read, 5), Interval(read, 6));
            }, ct);

    public Task<OAuthRefreshEnd> EndRefreshAsync(OAuthGrantKey key, Guid claim, long generation, OAuthRefreshOutcome outcome, OAuthSealedTokens? tokens,
        OperationContext call, CancellationToken ct) =>
        BesideAsync(call, key.Provider, "levee_oauth_refresh_end($1, $2, $3, $4, $5, $6, $7, $8, $9)",
            () => [
                .. Key(call, key), new() { Value = claim }, new() { Value = generation },
                new() { Value = outcome switch { OAuthRefreshOutcome.Refreshed => "refreshed", OAuthRefreshOutcome.Unsent => "unsent", _ => "spent" } },
                .. Tokens(tokens),
            ], async read =>
            {
                await read.ReadAsync(ct);
                return read.GetString(0) switch
                {
                    "kept" => OAuthRefreshEnd.Kept,
                    "changed" => OAuthRefreshEnd.Changed,
                    "lapsed" => OAuthRefreshEnd.Lapsed,
                    var other => throw new InvalidOperationException($"levee_oauth_refresh_end answered {other}, which isn't how a refresh ends."),
                };
            }, ct);

    public async Task DisconnectAsync(OAuthGrantKey key, OperationContext call, CancellationToken ct)
    {
        var db = (call.Unit as PostgresUnitOfWork)?.Context ?? throw new InvalidOperationException(OAuthGrantChecks.NoUnit.Format(call.Descriptor.Name, key.Provider));
        await db.Database.ExecuteSqlAsync(FormattableStringFactory.Create($"select {db.LeveeSchemaName()}.levee_oauth_disconnect({{0}}, {{1}}, {{2}})",
            call.Scope.Key ?? "", key.Provider, key.Connection), ct);
    }

    private static NpgsqlParameter[] Key(OperationContext call, OAuthGrantKey key) =>
        [new() { Value = call.Scope.Key ?? "" }, new() { Value = key.Provider }, new() { Value = key.Connection }];

    private static NpgsqlParameter[] Tokens(OAuthSealedTokens? tokens) =>
    [
        new() { Value = (object?)tokens?.Access ?? DBNull.Value, NpgsqlDbType = NpgsqlDbType.Bytea },
        new() { Value = (object?)(tokens?.Access is null ? null : tokens.AccessLeft()) ?? DBNull.Value, NpgsqlDbType = NpgsqlDbType.Interval },
        new() { Value = (object?)tokens?.Refresh ?? DBNull.Value, NpgsqlDbType = NpgsqlDbType.Bytea },
    ];

    private static byte[]? Bytes(NpgsqlDataReader read, int column) => read.IsDBNull(column) ? null : read.GetFieldValue<byte[]>(column);

    private static TimeSpan? Interval(NpgsqlDataReader read, int column) => read.IsDBNull(column) ? null : read.GetFieldValue<TimeSpan>(column);

    private static OAuthGrantState State(string state) => state switch
    {
        "connected" => OAuthGrantState.Connected,
        "refreshing" => OAuthGrantState.Refreshing,
        "spent" => OAuthGrantState.Spent,
        _ => OAuthGrantState.None,
    };

    /// <summary>One writer, committed in a transaction of its own under the operation's scope, beside its own.</summary>
    /// <param name="parameters">Made once the connection is open and scoped: a token's life left is asked as the write is submitted.</param>
    private static async Task<T> BesideAsync<T>(OperationContext call, string provider, string writer, Func<NpgsqlParameter[]> parameters, Func<NpgsqlDataReader, Task<T>> read,
        CancellationToken ct)
    {
        var (beside, schema, target) = await (call.Unit?.BesideAsync(ct)
            ?? throw new InvalidOperationException(OAuthGrantChecks.NoUnit.Format(call.Descriptor.Name, provider)));
        await using var connection = (NpgsqlConnection)beside;
        await connection.OpenAsync(ct);
        await using var tx = await connection.BeginTransactionAsync(ct);
        await PostgresBilledSendLedger.ScopeAsync(connection, tx, call.Scope, target, ct);
        // The writer's own name qualified: a set-returning one is read as a row, the rest as their one value.
        var qualified = writer.StartsWith("* from ", StringComparison.Ordinal) ? $"* from {schema}.{writer[7..]}" : $"{schema}.{writer}";
        await using var command = new NpgsqlCommand($"select {qualified}", connection, tx);
        command.Parameters.AddRange(parameters());
        T answer;
        await using (var reader = await command.ExecuteReaderAsync(ct))
        {
            answer = await read(reader);
        }
        await tx.CommitAsync(ct);
        return answer;
    }
}

/// <summary>A grant's tokens sealed under the app's Data Protection key ring, by the purposes <see cref="OAuthGrants"/> binds each to.</summary>
internal sealed class DataProtectionOAuthGrantSeal(IDataProtectionProvider? protection) : IOAuthGrantSeal
{
    public byte[] Seal(string[] purposes, byte[] plain) => Protector(purposes).Protect(plain);

    public byte[] Open(string[] purposes, byte[] ciphertext) => Protector(purposes).Unprotect(ciphertext);

    private IDataProtector Protector(string[] purposes) =>
        (protection ?? throw new InvalidOperationException(OAuthGrantStoreChecks.NoKeyRing.Format("A connection's OAuth grant is")))
        .CreateProtector(purposes[0], purposes[1..]);
}

internal static class OAuthGrantStoreChecks
{
    private const string Area = "Vendor calls";

    public static readonly StartupCheck NotInstalled = new(Area,
        "{0} by each connection's OAuth grant, and {1}: each grant is kept there, so the app doesn't start. "
        + "Fix: as the schema's owner, run LeveeSchema.Upgrade (migrationBuilder.UpgradeLeveeSchema() in a migration), then the runtime role's grants "
        + "(LeveeSchema.Grants, dotnet levee db grants); the Host starts once both have run.");

    public static readonly StartupCheck Reachable = new(Area,
        "{0} by each connection's OAuth grant, and the runtime role holds a privilege on {1} itself, so a query of the app's could read or change "
        + "a grant past Levee's writers. Fix: as the schema's owner, run this release's grants (LeveeSchema.Grants, dotnet levee db grants), which "
        + "reset the role to the writers alone, and take the role out of any predefined role that reads or writes every table "
        + "(pg_read_all_data, pg_write_all_data, pg_maintain).");

    public static readonly StartupCheck NoKeyRing = new(Area,
        "{0} sealed under the app's Data Protection key ring, and none is registered. Fix: register the key ring every node shares, persisted "
        + "and protected at rest, under one application name: services.AddDataProtection().SetApplicationName(\"<your-app>\").PersistKeysTo...(...).");

    public static readonly StartupCheck RingPerNode = new(Area,
        "{0} by each connection's OAuth grant, sealed under the app's Data Protection key ring, and no repository keeps the ring, so each node "
        + "keeps its own (a directory of its own, or memory): a grant one node keeps is unreadable to the next. Fix: keep the ring where every node "
        + "reads it, on services.AddDataProtection(): .PersistKeysToDbContext<<YourKeysContext>>(), .PersistKeysToStackExchangeRedis(<yourRedis>), "
        + ".PersistKeysToAzureBlobStorage(<yourBlobUri>, <yourCredential>).");

    public static readonly StartupCheck AppUnnamed = new(Area,
        "{0} by each connection's OAuth grant, sealed under the app's Data Protection key ring, and no application name is set, so Data Protection "
        + "tells this app apart by its directory, {1}: a node deployed to another directory reads no grant. Fix: name the app, the same on every node "
        + "and never changed once grants are kept: services.AddDataProtection().SetApplicationName(\"<your-app>\").");

    public static readonly StartupCheck ProtectorElsewhere = new(Area,
        "{0} by each connection's OAuth grant, and grants would be sealed by an IDataProtectionProvider, {1}, that doesn't use the key ring "
        + "the app keeps: every grant it seals is lost with it, at the latest as the process ends. Fix: leave grants to the ring "
        + "services.AddDataProtection() keeps: remove UseEphemeralDataProtectionProvider(), or the IDataProtectionProvider registered in place of "
        + "Data Protection's own.");

    public static readonly StartupCheck RingThatDoesntSeal = new(Area,
        "{0} by each connection's OAuth grant, but the Data Protection key ring doesn't open what it seals: {1}. Fix: make the ring readable and "
        + "writable by every node (its key store reachable, its keys' protection, a KMS key or a certificate, available here).");

    /// <summary>Its subject, as each message opens: the providers whose connections' grants Levee keeps; empty when there are none.</summary>
    public static string Named(IEnumerable<OAuthGrantUse> uses)
    {
        var providers = uses.Select(u => u.Provider).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        return providers switch
        {
            [] => "",
            [var one] => $"{one} authenticates",
            _ => $"{string.Join(", ", providers)} authenticate",
        };
    }

    /// <summary>
    /// What the runtime role, in its own transaction, finds of the grants' tables and writers: null when they're there and
    /// reached through the writers alone. Asked only where a provider's grants are Levee's to keep.
    /// </summary>
    public static async Task<string?> MissingAsync(DbContext db, IEnumerable<OAuthGrantUse> uses, CancellationToken ct)
    {
        if (Named(uses) is not { Length: > 0 } named)
        {
            return null;
        }
        var schema = db.LeveeSchemaName();
        var tables = new[] { $"{schema}.{LeveeSchema.OAuthGrantTable}", $"{schema}.{LeveeSchema.OAuthCodeTable}" };
        var writers = LeveeSchema.OAuthGrantFunctions(schema);
        // Read from the ACLs, so a privilege a later Postgres adds is one too: ownership, or any entry for the role, a role it
        // belongs to or PUBLIC, on the table or a column of it; or a predefined role that reaches every table with no entry.
        static string Held(string relation) => $"""
            (exists (select 1 from pg_catalog.pg_class c where c.oid = to_regclass('{relation}') and pg_has_role(current_user, c.relowner, 'member'))
              or exists (select 1 from pg_catalog.pg_class c cross join lateral aclexplode(c.relacl) x
                         where c.oid = to_regclass('{relation}') and c.relacl is not null and (x.grantee = 0 or pg_has_role(current_user, x.grantee, 'member')))
              or exists (select 1 from pg_catalog.pg_attribute a cross join lateral aclexplode(a.attacl) x
                         where a.attrelid = to_regclass('{relation}') and a.attacl is not null and (x.grantee = 0 or pg_has_role(current_user, x.grantee, 'member'))))
            """;
        var found = await db.Database.SqlQuery<string>(FormattableStringFactory.Create($$"""
            select case
              when {{string.Join(" or ", tables.Select(t => $"to_regclass('{t}') is null"))}}
                or {{string.Join(" or ", writers.Select(w => $"to_regprocedure('{w}') is null"))}}
                then 'missing'
              when exists (select 1 from pg_catalog.pg_roles r where r.rolname in ('pg_read_all_data', 'pg_write_all_data', 'pg_maintain')
                           and pg_has_role(current_user, r.oid, 'member')) then 'every table'
              when {{Held(tables[0])}} then '{{tables[0]}}'
              when {{Held(tables[1])}} then '{{tables[1]}}'
              when not ({{string.Join(" and ", writers.Select(w => $"has_function_privilege(to_regprocedure('{w}'), 'execute')"))}}) then 'ungranted'
              else 'ok' end as "Value"
            """)).SingleAsync(ct);
        return found switch
        {
            "ok" => null,
            "missing" => OAuthGrantStoreChecks.NotInstalled.Format(named, $"{schema}'s Levee schema has no {LeveeSchema.OAuthGrantTable}, {LeveeSchema.OAuthCodeTable} or their writers (an installation from before 0.11.0)"),
            "ungranted" => OAuthGrantStoreChecks.NotInstalled.Format(named, "the runtime role isn't granted their writers"),
            "every table" => OAuthGrantStoreChecks.Reachable.Format(named, $"every table, {tables[0]} among them,"),
            _ => OAuthGrantStoreChecks.Reachable.Format(named, found),
        };
    }
}

/// <summary>
/// The key ring a Host keeping connections' grants seals them under, as it starts: registered, Data Protection's own and
/// sealing what it opens; outside Development, kept where every node reads it and under an application name of the app's,
/// not its directory.
/// </summary>
internal sealed class OAuthKeyRingAtStart : IStartCheck
{
    public static readonly OAuthKeyRingAtStart Instance = new();

    private static readonly byte[] Probe = "levee:oauth-at-start"u8.ToArray();

    public Task<IReadOnlyList<string>> ProblemsAsync(IServiceProvider services, CancellationToken ct)
    {
        if (OAuthGrantStoreChecks.Named(services.GetServices<OAuthGrantUse>()) is not { Length: > 0 } named)
        {
            return Task.FromResult<IReadOnlyList<string>>([]);
        }
        if (services.GetService<IDataProtectionProvider>() is not { } protection)
        {
            return Task.FromResult<IReadOnlyList<string>>([OAuthGrantStoreChecks.NoKeyRing.Format($"{named} by each connection's OAuth grant,")]);
        }
        var problems = new List<string>();
        if (services.GetService<IHostEnvironment>() is { } environment && !environment.IsDevelopment())
        {
            if (services.GetService<IOptions<KeyManagementOptions>>()?.Value.XmlRepository is null)
            {
                problems.Add(OAuthGrantStoreChecks.RingPerNode.Format(named));
            }
            var directory = environment.ContentRootPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var discriminator = services.GetService<IOptions<DataProtectionOptions>>()?.Value.ApplicationDiscriminator;
            if (string.IsNullOrWhiteSpace(discriminator)
                || string.Equals(discriminator.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar), directory, StringComparison.Ordinal))
            {
                problems.Add(OAuthGrantStoreChecks.AppUnnamed.Format(named, directory));
            }
        }
        try
        {
            var protector = protection.CreateProtector(OAuthGrants.Purpose, "levee:start");
            var probe = protector.Protect(Probe);
            if (!protector.Unprotect(probe).AsSpan().SequenceEqual(Probe))
            {
                problems.Add(OAuthGrantStoreChecks.RingThatDoesntSeal.Format(named, "what it sealed opened as something else"));
            }
            // Data Protection's payload names its key after a magic header: one the ring's key manager doesn't hold was made by a
            // provider in its place (an ephemeral one).
            else if (!(probe is [0x09, 0xF0, 0xC9, 0xF0, ..] && probe.Length >= 20 && services.GetService<IKeyManager>() is { } keys
                && keys.GetAllKeys().Any(k => k.KeyId == new Guid(probe.AsSpan(4, 16)))))
            {
                problems.Add(OAuthGrantStoreChecks.ProtectorElsewhere.Format(named, protection.GetType().Name));
            }
        }
        catch (System.Security.Cryptography.CryptographicException e)
        {
            problems.Add(OAuthGrantStoreChecks.RingThatDoesntSeal.Format(named, e.Message));
        }
        return Task.FromResult<IReadOnlyList<string>>(problems);
    }
}
