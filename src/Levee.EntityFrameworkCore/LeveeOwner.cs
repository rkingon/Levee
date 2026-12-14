using System.Runtime.CompilerServices;

namespace Levee.EntityFrameworkCore;

/// <summary>
/// Work as the database's owner, outside any operation: a Tool's migrations and role bootstrap. Everything else reaches the
/// database only inside an operation's unit of work (LEVEE018 holds this to Tools and tests).
/// </summary>
[Brief("A tenant the platform seeds, and its first member",
    Shape = "A verb the app writes in its Tool (the scaffold's has none): LeveeOwner.GrantMembershipAsync(transaction, tenant, subject, \"<top role>\", ct) in the owner's own transaction, into a tenant with no member yet; dotnet levee dev tool -- first-member <tenant> <subject> in development. Every later member through an operation.",
    Index = "`LeveeOwner.GrantMembershipAsync` in a verb of the Tool's",
    Doc = "docs/postgres.md#A tenant the platform seeds")]
public static class LeveeOwner
{
    // A count, not a flag: runs may nest and end in any order, and owner work lasts until the last has ended.
    private static readonly AsyncLocal<StrongBox<int>> Depth = new();

    internal static bool IsActive => Depth.Value is { Value: > 0 };

    /// <summary>
    /// Holds <paramref name="transaction"/>, the owner's own, across every scope and every holder's rows until it ends.
    /// Levee forces row-level security, so its policies bind the tables' owner too: a Tool's bootstrap write (the first
    /// operator, seeded before any exists to add one through the platform) is refused without it. A Tool's alone (LEVEE018).
    /// </summary>
    public static Task AcrossScopesAsync(System.Data.Common.DbTransaction transaction, CancellationToken ct) => AcrossScopesAsync(transaction, "public", ct);

    /// <summary>As <see cref="AcrossScopesAsync(System.Data.Common.DbTransaction, CancellationToken)"/>, where Levee's objects are in <paramref name="schema"/>.</summary>
    public static async Task AcrossScopesAsync(System.Data.Common.DbTransaction transaction, string schema, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(transaction);
        ArgumentNullException.ThrowIfNull(schema);
        if (!System.Text.RegularExpressions.Regex.IsMatch(schema, "^[a-z_][a-z0-9_]{0,62}$"))
        {
            throw new ArgumentException(PostgresChecks.NotAnIdentifier.Format(schema, nameof(schema)), nameof(schema));
        }
        var connection = transaction.Connection
            ?? throw new InvalidOperationException("The transaction has ended: hold an open one across scopes, before its first write.");
        // The owner's is the most privileged connection there is, and a Tool has no start to judge it at.
        if (DatabaseTls.OwnerProblem(connection) is { } unverified)
        {
            throw new InvalidOperationException(unverified);
        }
        await using var platform = connection.CreateCommand();
        platform.Transaction = transaction;
        // The owner's alone, by name: a runtime role's transaction across scopes would be a platform operation no access policy
        // decided, and a member of the owner's role may hold it without its rights (granted with neither inherit nor set).
        // Local to the transaction: its commit or rollback ends it, so nothing after runs across scopes unasked.
        platform.CommandText = $"""
            select set_config('levee.platform', 'on', true), set_config('levee.holders', 'any', true), current_user::text
            from pg_catalog.pg_class c join pg_catalog.pg_namespace n on n.oid = c.relnamespace
            where n.nspname = '{schema}' and c.relname = 'levee_audit' and c.relowner = (select oid from pg_catalog.pg_roles where rolname = current_user)
            """;
        if (await platform.ExecuteScalarAsync(ct) is null)
        {
            throw new InvalidOperationException(PostgresChecks.AcrossScopesNotOwner.Format(schema));
        }
        // What the owner writes across scopes is no operation's, so no audit record moves a partition's generation: the one
        // every kept read is under moves instead, as this transaction commits.
        await using var moved = connection.CreateCommand();
        moved.Transaction = transaction;
        moved.CommandText = $"""
            do $levee$ begin
              if to_regprocedure('{schema}.levee_read_generation_count(text)') is not null then
                perform {schema}.levee_read_generation_count(null);
              end if;
            end $levee$
            """;
        await moved.ExecuteNonQueryAsync(ct);
    }

    /// <summary>
    /// Claims <paramref name="key"/> for <paramref name="partition"/> under the parent the partition is mapped to, in the owner's
    /// transaction held across scopes (<see cref="AcrossScopesAsync(System.Data.Common.DbTransaction, CancellationToken)"/>):
    /// a Tool's backfill of what was written before claims were (a conversation's route, an event already written), so that
    /// routing that reads them finds them. A claim made already, live or by an earlier run, is kept, never moved; a partition
    /// with no parent claims nothing. The partition's mapping row is held for share, so a move waits for the backfill's commit.
    /// </summary>
    /// <returns>Whether it made the claim.</returns>
    public static Task<bool> BackfillClaimAsync(System.Data.Common.DbTransaction transaction, ClaimKind kind, string key, string partition, CancellationToken ct) =>
        BackfillClaimAsync(transaction, kind, key, partition, "public", ct);

    /// <summary>As <see cref="BackfillClaimAsync(System.Data.Common.DbTransaction, ClaimKind, string, string, CancellationToken)"/>, where Levee's objects are in <paramref name="schema"/>.</summary>
    public static async Task<bool> BackfillClaimAsync(System.Data.Common.DbTransaction transaction, ClaimKind kind, string key, string partition, string schema,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(transaction);
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentException.ThrowIfNullOrWhiteSpace(partition);
        ArgumentNullException.ThrowIfNull(schema);
        LeveeSchema.Identifier(schema, nameof(schema));
        var connection = transaction.Connection
            ?? throw new InvalidOperationException("The transaction has ended: hold an open one across scopes, before its first claim.");
        if (await PlatformAsync(transaction, schema, ct) is false)
        {
            throw new InvalidOperationException(PostgresChecks.BackfillNotAcrossScopes.Format(schema));
        }
        await using var claim = connection.CreateCommand();
        claim.Transaction = transaction;
        // Across scopes, as only the owner's transaction is by AcrossScopesAsync: the claim names a partition no scope chose.
        claim.CommandText = $"""
            with mapped as (
              select m.parent, m.partition from {schema}.{LeveeSchema.ScopeParentTable} m
              where m.partition = $3 and {schema}.levee_platform() for share
            )
            insert into {schema}.{LeveeSchema.PartitionClaimTable} (parent, kind, key, partition)
              select mapped.parent, $1, $2, mapped.partition from mapped
              on conflict do nothing
            returning 1
            """;
        foreach (var value in new object[] { ClaimKinds.Text(kind), key, partition })
        {
            var parameter = claim.CreateParameter();
            parameter.Value = value;
            claim.Parameters.Add(parameter);
        }
        return await claim.ExecuteScalarAsync(ct) is not null;
    }

    /// <summary>
    /// Makes <paramref name="subject"/> a member of <paramref name="partition"/> as <paramref name="role"/>, in the owner's own
    /// transaction: a Tool's bootstrap of a partition's first member (its owner, the top role), before anyone is there to grant
    /// it through an operation. A membership there already is kept as it is, so a rerun never demotes anyone. Its partition's
    /// kept reads are dropped as it commits. A Tool's alone (LEVEE018).
    /// </summary>
    /// <returns>Whether it made the membership.</returns>
    public static Task<bool> GrantMembershipAsync(System.Data.Common.DbTransaction transaction, string partition, string subject, string role, CancellationToken ct) =>
        GrantMembershipAsync(transaction, partition, subject, role, "public", ct);

    /// <summary>As <see cref="GrantMembershipAsync(System.Data.Common.DbTransaction, string, string, string, CancellationToken)"/>, where Levee's objects are in <paramref name="schema"/>.</summary>
    public static async Task<bool> GrantMembershipAsync(System.Data.Common.DbTransaction transaction, string partition, string subject, string role, string schema,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(transaction);
        ArgumentException.ThrowIfNullOrWhiteSpace(partition);
        ArgumentException.ThrowIfNullOrWhiteSpace(subject);
        ArgumentException.ThrowIfNullOrWhiteSpace(role);
        ArgumentNullException.ThrowIfNull(schema);
        LeveeSchema.Identifier(schema, nameof(schema));
        if (partition.Contains(WorkScope.PartitionSeparator, StringComparison.Ordinal))
        {
            throw new ArgumentException($"A membership is a partition's, what's before a scope key's first '{WorkScope.PartitionSeparator}': '{partition}' isn't one.", nameof(partition));
        }
        var connection = transaction.Connection
            ?? throw new InvalidOperationException("The transaction has ended: grant in an open one.");
        // The partition's turn first, as every change of an operation's takes it.
        await using (var turn = connection.CreateCommand())
        {
            turn.Transaction = transaction;
            turn.CommandText = $"select {schema}.levee_membership_turn($1)::text";
            var parameter = turn.CreateParameter();
            parameter.Value = partition;
            turn.Parameters.Add(parameter);
            await turn.ExecuteScalarAsync(ct);
        }
        await using var grant = connection.CreateCommand();
        grant.Transaction = transaction;
        grant.CommandText = $"""
            with made as (
              insert into {schema}.{LeveeSchema.MembershipTable} (partition, subject, role) values ($1, $2, $3)
              on conflict do nothing returning partition
            )
            select {schema}.levee_read_generation_count(made.partition)::text from made
            """;
        foreach (var value in new object[] { partition, subject, role })
        {
            var parameter = grant.CreateParameter();
            parameter.Value = value;
            grant.Parameters.Add(parameter);
        }
        return await grant.ExecuteScalarAsync(ct) is not null;
    }

    /// <summary>
    /// Makes <paramref name="subject"/> a member of <paramref name="parent"/> (an organization) as <paramref name="role"/>, in the
    /// owner's own transaction: a Tool's import of an existing installation's members into Levee's, as
    /// <see cref="GrantMembershipAsync(System.Data.Common.DbTransaction, string, string, string, CancellationToken)"/> is a
    /// partition's. A membership there already is kept as it is, so a rerun never demotes anyone; the parent's key is the one its
    /// column spells. The memberships it leaves at commit must include a holder of the top role, which nothing here checks (the
    /// Tool knows no roles): import the owner too, and a subject already a member keeps their role. Every kept read is dropped as
    /// it commits, since the role reaches every partition under the parent. A Tool's alone (LEVEE018).
    /// </summary>
    /// <returns>Whether it made the membership.</returns>
    public static Task<bool> GrantParentMembershipAsync(System.Data.Common.DbTransaction transaction, string parent, string subject, string role, CancellationToken ct) =>
        GrantParentMembershipAsync(transaction, parent, subject, role, "public", ct);

    /// <summary>As <see cref="GrantParentMembershipAsync(System.Data.Common.DbTransaction, string, string, string, CancellationToken)"/>, where Levee's objects are in <paramref name="schema"/>.</summary>
    public static async Task<bool> GrantParentMembershipAsync(System.Data.Common.DbTransaction transaction, string parent, string subject, string role, string schema,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(transaction);
        ArgumentException.ThrowIfNullOrWhiteSpace(parent);
        ArgumentException.ThrowIfNullOrWhiteSpace(subject);
        ArgumentException.ThrowIfNullOrWhiteSpace(role);
        ArgumentNullException.ThrowIfNull(schema);
        LeveeSchema.Identifier(schema, nameof(schema));
        var connection = transaction.Connection
            ?? throw new InvalidOperationException("The transaction has ended: grant in an open one.");
        // The parent's turn first, under the key its column spells, as every change of an operation's takes it.
        string spelled;
        await using (var turn = connection.CreateCommand())
        {
            turn.Transaction = transaction;
            turn.CommandText = $"select k.parent, {schema}.levee_parent_membership_turn(k.parent)::text from (select {schema}.levee_parent_key($1) as parent) k";
            var parameter = turn.CreateParameter();
            parameter.Value = parent;
            turn.Parameters.Add(parameter);
            await using var read = await turn.ExecuteReaderAsync(ct);
            await read.ReadAsync(ct);
            spelled = read.GetString(0);
        }
        await using var grant = connection.CreateCommand();
        grant.Transaction = transaction;
        // A parent's role reaches every partition under it, so the generation every kept read holds moves, not one partition's.
        grant.CommandText = $"""
            with made as (
              insert into {schema}.{LeveeSchema.ParentMembershipTable} (parent, subject, role) values ($1, $2, $3)
              on conflict do nothing returning parent
            )
            select {schema}.levee_read_generation_count(null)::text from made
            """;
        foreach (var value in new object[] { spelled, subject, role })
        {
            var parameter = grant.CreateParameter();
            parameter.Value = value;
            grant.Parameters.Add(parameter);
        }
        return await grant.ExecuteScalarAsync(ct) is not null;
    }

    /// <summary>
    /// Adopts a client an app already has (from the provider it moves from) as a registered client of <paramref name="scopeKey"/>,
    /// in the owner's own transaction: <paramref name="clientId"/> is the app's own, held by the row for good, and
    /// <paramref name="secretSha256"/> the SHA-256 of its secret's UTF-8 bytes, the one hash Levee keeps, so a secret that's
    /// high-entropy, as a client's is, is all it's fit for. Limited to <paramref name="access"/>, let in at once, and pending
    /// until its first token, which makes the provider's copy with the secret it presents. A rerun with the same values keeps
    /// the row as it is (revoked, or active, included); an id or row another holds is refused. A Tool's alone (LEVEE018).
    /// </summary>
    /// <returns>Whether it made the row.</returns>
    public static Task<bool> AdoptClientAsync(System.Data.Common.DbTransaction transaction, string scopeKey, Guid id, string clientId, byte[] secretSha256,
        IReadOnlyCollection<string> access, CancellationToken ct) =>
        AdoptClientAsync(transaction, scopeKey, id, clientId, secretSha256, access, "public", ct);

    /// <summary>As <see cref="AdoptClientAsync(System.Data.Common.DbTransaction, string, Guid, string, byte[], IReadOnlyCollection{string}, CancellationToken)"/>, where Levee's objects are in <paramref name="schema"/>.</summary>
    public static async Task<bool> AdoptClientAsync(System.Data.Common.DbTransaction transaction, string scopeKey, Guid id, string clientId, byte[] secretSha256,
        IReadOnlyCollection<string> access, string schema, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(transaction);
        ArgumentException.ThrowIfNullOrWhiteSpace(scopeKey);
        ArgumentNullException.ThrowIfNull(secretSha256);
        ArgumentNullException.ThrowIfNull(access);
        ArgumentNullException.ThrowIfNull(schema);
        LeveeSchema.Identifier(schema, nameof(schema));
        if (ClientText.Unadoptable(clientId, []) is { } shape)
        {
            throw new ArgumentException(PostgresChecks.ClientUnadoptable.Format(clientId, shape), nameof(clientId));
        }
        if (secretSha256.Length != 32)
        {
            throw new ArgumentException("A client's secret is adopted as its SHA-256, 32 bytes of the secret's UTF-8.", nameof(secretSha256));
        }
        if (access.Count == 0 || access.Any(a => string.IsNullOrWhiteSpace(a) || a.Any(char.IsWhiteSpace)))
        {
            throw new ArgumentException("A client is adopted for one access word or more, each without spaces: an operation's access.", nameof(access));
        }
        var words = access.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        var connection = transaction.Connection
            ?? throw new InvalidOperationException("The transaction has ended: adopt in an open one.");
        // Each check below must see what committed while this waited for the lock: a snapshot taken before it would not.
        if (await ScalarAsync(connection, transaction, "select current_setting('transaction_isolation')", ct) != "read committed")
        {
            throw new InvalidOperationException(PostgresChecks.ClientAdoptedIsolated.Format(clientId));
        }
        // Before any schema's leads are looked for: one whose first leads are written in a transaction still open has a table this
        // couldn't see, let alone lock. Before the id's reservation too, so two adopting several ids each never wait on the other's.
        await ScalarAsync(connection, transaction, $"select {LeveeSchema.CredentialLeadsLock}::text", ct);
        // The row is API access's, installed by its module where the app composes it.
        if (await ScalarAsync(connection, transaction, $"select to_regclass('{schema}.{LeveeSchema.RegisteredClientTable}')::text", ct) is null)
        {
            throw new InvalidOperationException(PostgresChecks.ClientAdoptedUninstalled.Format(clientId, schema));
        }
        // Held until this commits, as the Tool's save of a client holds it, so the two never both find the id free.
        await ScalarAsync(connection, transaction, "select pg_advisory_xact_lock(hashtextextended($1, 0))::text", ct, ClientText.Reservation(clientId));
        // Every schema's leads, since their clients share one identity provider, hold still until this commits, as the owner's change
        // of them waits: an adopted id never starts with one, so it's never read as a client Levee made.
        var tables = new List<string>();
        await using (var found = connection.CreateCommand())
        {
            found.Transaction = transaction;
            found.CommandText = $"""
                select format('%I.%I', n.nspname, c.relname) from pg_catalog.pg_class c join pg_catalog.pg_namespace n on n.oid = c.relnamespace
                where c.relname = '{LeveeSchema.CredentialLeadTable}' and c.relkind = 'r' order by 1
                """;
            await using var reader = await found.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                tables.Add(reader.GetString(0));
            }
        }
        var leads = new List<string>();
        foreach (var table in tables)
        {
            await using var listed = connection.CreateCommand();
            listed.Transaction = transaction;
            listed.CommandText = $"lock table {table} in share mode; select lead from {table}";
            await using var reader = await listed.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                leads.Add(reader.GetString(0));
            }
        }
        if (ClientText.Unadoptable(clientId, leads) is { } why)
        {
            throw new ArgumentException(PostgresChecks.ClientUnadoptable.Format(clientId, why), nameof(clientId));
        }
        var applications = await ScalarAsync(connection, transaction, """select to_regclass('identity."OpenIddictApplications"')::text""", ct) is not null;
        var accounts = await ScalarAsync(connection, transaction, """select to_regclass('identity."AspNetUsers"')::text""", ct) is not null;
        // The provider's application at the id is only ever this row's own copy, made at its first token.
        if (applications
            && await ScalarAsync(connection, transaction, """select coalesce(a."Properties", '') from identity."OpenIddictApplications" a where a."ClientId" = $1""", ct, clientId)
                is { } properties
            && !CopyOf(properties, id))
        {
            throw new InvalidOperationException(PostgresChecks.ClientAdoptedElsewhere.Format(clientId, "an application of the identity provider's that the Tool or a third party registered"));
        }
        // Its tokens' subject, lvs/<id>, is no one else's: no application's id, no account's.
        var subject = ClientText.AdoptedLead + clientId;
        if (applications && await ScalarAsync(connection, transaction, """select 'held' from identity."OpenIddictApplications" a where a."ClientId" = $1""", ct, subject) is not null
            || accounts && await ScalarAsync(connection, transaction, """select 'held' from identity."AspNetUsers" u where u."Id" = $1""", ct, subject) is not null)
        {
            throw new InvalidOperationException(PostgresChecks.ClientAdoptedElsewhere.Format(clientId, $"the subject its tokens name it by, {subject}, is an application's or an account's, which"));
        }
        // This schema's own row is the insert's below to find, so a rerun keeps it.
        if (await RegisteredClientHolderAsync(transaction, clientId, besides: schema, ct) is { } other)
        {
            throw new InvalidOperationException(PostgresChecks.ClientAdoptedElsewhere.Format(clientId, $"a registered client's row in {other}"));
        }
        if (await ScalarAsync(connection, transaction, $"""
                insert into {schema}.{LeveeSchema.RegisteredClientTable} (id, client_id, hash, scope_key, access, issued_by, adopted)
                  values ($1, $2, $3, $4, $5, '{ClientText.Adopter}', true)
                on conflict do nothing returning 'made'
                """, ct, id, clientId, secretSha256, scopeKey, words) is not null)
        {
            return true;
        }
        // A rerun finds its own row as it made it; anything else holds the id or the row.
        var same = await ScalarAsync(connection, transaction, $"""
            select 'same' from {schema}.{LeveeSchema.RegisteredClientTable} c
            where c.id = $1 and c.client_id = $2 and c.hash = $3 and c.scope_key = $4 and c.parent is null and c.access = $5
            """, ct, id, clientId, secretSha256, scopeKey, words);
        return same is not null ? false
            : throw new InvalidOperationException(PostgresChecks.ClientAdoptedElsewhere.Format(clientId, "a registered client's row other than this one, or this row's id with other values"));
    }

    /// <summary>
    /// The registered client's table, in whichever schema Levee's objects are, whose row holds <paramref name="clientId"/>, revoked
    /// or not, or null: before its first token a row has no copy at the identity provider to find, and an id a row has held is its
    /// for good. The Tool's save of a client and an adoption each ask it, under the id's reservation.
    /// </summary>
    internal static async Task<string?> RegisteredClientHolderAsync(System.Data.Common.DbTransaction transaction, string clientId, string? besides,
        CancellationToken ct)
    {
        var connection = transaction.Connection
            ?? throw new InvalidOperationException("The transaction has ended: look for a client's id in an open one.");
        var tables = new List<(string Schema, string Table)>();
        await using (var find = connection.CreateCommand())
        {
            find.Transaction = transaction;
            find.CommandText = $"""
                select n.nspname, format('%I.%I', n.nspname, c.relname) from pg_catalog.pg_class c join pg_catalog.pg_namespace n on n.oid = c.relnamespace
                where c.relname = '{LeveeSchema.RegisteredClientTable}' and c.relkind = 'r'
                """;
            await using var reader = await find.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                tables.Add((reader.GetString(0), reader.GetString(1)));
            }
        }
        foreach (var (schema, table) in tables)
        {
            if (schema != besides && await ScalarAsync(connection, transaction, $"select 'held' from {table} where client_id = $1", ct, clientId) is not null)
            {
                return table;
            }
        }
        return null;
    }

    // An application with no properties (OpenIddict keeps none as null) is no copy, as one of another row's isn't.
    private static bool CopyOf(string properties, Guid id)
    {
        if (properties.Length == 0)
        {
            return false;
        }
        try
        {
            using var json = System.Text.Json.JsonDocument.Parse(properties);
            return json.RootElement.ValueKind == System.Text.Json.JsonValueKind.Object
                && json.RootElement.TryGetProperty(ClientText.CopyProperty, out var row) && row.ValueKind == System.Text.Json.JsonValueKind.String
                && Guid.TryParse(row.GetString(), out var copied) && copied == id;
        }
        catch (System.Text.Json.JsonException)
        {
            return false;
        }
    }

    private static async Task<string?> ScalarAsync(System.Data.Common.DbConnection connection, System.Data.Common.DbTransaction transaction, string sql,
        CancellationToken ct, params object[] values)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        foreach (var value in values)
        {
            var parameter = command.CreateParameter();
            parameter.Value = value;
            command.Parameters.Add(parameter);
        }
        return await command.ExecuteScalarAsync(ct) as string;
    }

    private static async Task<bool> PlatformAsync(System.Data.Common.DbTransaction transaction, string schema, CancellationToken ct)
    {
        await using var platform = transaction.Connection!.CreateCommand();
        platform.Transaction = transaction;
        platform.CommandText = $"select {schema}.levee_platform()";
        return await platform.ExecuteScalarAsync(ct) is true;
    }

    /// <summary>Lets the context run commands outside an operation until disposed.</summary>
    public static IDisposable Run()
    {
        var depth = Depth.Value ??= new StrongBox<int>();
        depth.Value++;
        return new Scope(depth);
    }

    private sealed class Scope(StrongBox<int> depth) : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                depth.Value--;
            }
        }
    }
}
