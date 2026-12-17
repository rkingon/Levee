using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;

namespace Levee.EntityFrameworkCore;

/// <summary>Where a connection root's table holds its rows, as Levee's own policies on it say.</summary>
internal enum RootLevel
{
    Scope,

    /// <summary>By the scope's partition (<c>EnableScopePartitionIsolation</c>): bound to the partition, any of its subscopes.</summary>
    Partition,
    Parent,
    Platform,
}

/// <summary>
/// A root's table's isolation, proven from its policies: the level, the column that names the owner (none for the platform's)
/// and its type, and whether only platform operations write its rows, so the caller a row binds can read it and never write it.
/// </summary>
/// <param name="Holder">The column its rows' holder is in, where its scope's isolation is narrowed by holder (<c>levee_holder</c>).</param>
internal sealed record RootIsolation(RootLevel Level, string? Column, bool OnlyPlatformWrites, string? Type = null, string? Holder = null);

/// <summary>A name the model holds, quoted as Postgres reads it whatever it is.</summary>
internal static class Identifiers
{
    public static string Quote(string name) => $"\"{name.Replace("\"", "\"\"", StringComparison.Ordinal)}\"";
}


/// <summary>
/// Proves how a table is isolated from its policies, as Levee's installers write them: forced row-level security, exactly
/// one of their sets of policies, each for the command, roles and permissiveness they're made with, its predicates the text
/// Postgres prints for them, and its dependencies exactly Levee's own functions and the owner's column. Anything else is no
/// isolation Levee binds to: a delivery's connection root and its children, a sealed row's handover, a plan's tables.
/// Each predicate is read in either of two forms, whole: each of Levee's calls as it is, or each in a scalar subquery read
/// once a statement, so the Host proves a table whichever form the Tool that installed it writes.
/// </summary>
internal static class TableIsolation
{
    // Plain: the policy depends on nothing but Levee's functions and its own table: an operator, a cast, a type or a collation
    // of the app's, which can print as Postgres's own, makes it no isolation Levee wrote.
    private sealed record Policy(string Name, string Command, bool Permissive, bool Public, bool Plain, string? Using, string? Check, string[] Columns,
        string[] Printed, string[] Types, long[] Functions, bool[] Numbers);

    /// <param name="platformOnly">Whether <c>EnablePlatformOnly</c>'s policy is an isolation too: a credential handed in a long step's own read is
    /// read as its caller, whom that policy shows no row unless it's the platform; no delivery is bound to such a table.</param>
    /// <param name="held">Whether a holder's policy (<c>EnableScopeHolderIsolation</c>) over a scope's or a partition's isolation is one
    /// too: only where what reads the table reads each row as its own holder's, as a long step's handover does (its process's
    /// holder) and a delivery's binding does (the row's holder, read reaching every holder).</param>
    /// <param name="oid">The table by its oid, where the role reaches it only through a view in a schema it can't name.</param>
    public static async Task<(RootIsolation? Isolation, string Problem)> ProveAsync(DbContext db, string relation, CancellationToken ct, bool platformOnly = false,
        bool held = false, long? oid = null)
    {
        var (problem, policies, platform, scope, parent, writer) = await ReadAsync(db, relation, ct, oid);
        if (problem is not null)
        {
            return (null, problem);
        }
        if (policies.FirstOrDefault(p => p.Name == LeveeSchema.HolderPolicy) is not { } holder)
        {
            return Judge(policies, platform, scope, parent, writer, platformOnly);
        }
        if (!held)
        {
            return (null, $"its rows are held by holder ({LeveeSchema.HolderPolicy}), which this doesn't read as their holder");
        }
        if (!IsHolder(holder, await HolderFunctionsAsync(db, ct)))
        {
            return (null, $"its {LeveeSchema.HolderPolicy} policy isn't the one EnableScopeHolderIsolation writes");
        }
        var (isolation, beneath) = Judge([.. policies.Where(p => p != holder)], platform, scope, parent, writer, platformOnly: false);
        return isolation is { Level: RootLevel.Scope or RootLevel.Partition, OnlyPlatformWrites: false }
            ? (isolation with { Holder = holder.Columns[0] }, "")
            : (null, isolation is null ? beneath : "a holder is inside a scope's or a partition's isolation, and its other policies are another's");
    }

    /// <summary>The oids of this installation's holder functions, <c>levee_holder()</c> and <c>levee_holders_any()</c>; none where it predates them.</summary>
    private static async Task<long[]> HolderFunctionsAsync(DbContext db, CancellationToken ct)
    {
        var levee = db.LeveeSchemaName();
        await using var command = db.Database.GetDbConnection().CreateCommand();
        command.Transaction = db.Database.CurrentTransaction?.GetDbTransaction();
        command.CommandText = """
            select coalesce(pg_catalog.to_regprocedure(pg_catalog.quote_ident(@levee) || '.levee_holder()')::oid::int8, 0),
              coalesce(pg_catalog.to_regprocedure(pg_catalog.quote_ident(@levee) || '.levee_holders_any()')::oid::int8, 0)
            """;
        command.Parameters.Add(new NpgsqlParameter<string>("levee", levee));
        await using var reader = await command.ExecuteReaderAsync(ct);
        await reader.ReadAsync(ct);
        return [reader.GetInt64(0), reader.GetInt64(1)];
    }

    // Restrictive, for every command, its check its using, over one column of a key's type, reading Levee's two holder functions alone.
    private static bool IsHolder(Policy p, long[] functions) =>
        functions.All(f => f != 0) && p is { Command: "*", Permissive: false, Public: true, Plain: true, Columns: [_], Printed: [var printed], Types: [var type] }
        && IsKeyType(type) && p.Using is { } predicate && Holder(printed, type).Contains(predicate) && p.Check == p.Using
        && p.Functions.Order().SequenceEqual(functions.Order());

    /// <summary>
    /// The predicate <see cref="LeveeSchema.HolderIsolation"/> writes for a holder column of <paramref name="type"/>, as Postgres
    /// prints it, and the same with each of Levee's calls read once a statement.
    /// </summary>
    private static string[] Holder(string column, string type)
    {
        var owner = type == "text" ? column : $"({column})::text";
        return [$"(levee_holders_any() OR ({column} IS NULL) OR ({owner} = {Key("levee_holder()", once: false)}))",
            $"({Once("levee_holders_any()")} OR ({column} IS NULL) OR ({owner} = {Key("levee_holder()", once: true)}))"];
    }

    /// <summary>
    /// Each policy on the table <paramref name="oid"/> names that's named as one of Levee's comparing a key (its scope's, its
    /// partition's, its parent's), as it isn't what Levee's installer writes now, with its write policy beside a read one; a
    /// write policy whose read is gone, named with the installer that puts both back on <paramref name="relation"/>; and Levee's
    /// policies there together, where they're more than one installer's, since Postgres admits a row any one of them admits.
    /// Apart from those, a policy keyed by a column of no key's type, with the migration that moves it. None where all are.
    /// Policies of other names are the app's own, not judged here.
    /// </summary>
    public static async Task<(IReadOnlyList<string> Inexact, IReadOnlyList<string> Unkeyed)> KeysUnheldAsync(DbContext db, long oid, string relation,
        CancellationToken ct)
    {
        var (problem, policies, platform, scope, parent, writer) = await ReadAsync(db, "", ct, oid);
        if (problem is not null)
        {
            return ([problem], []);
        }
        var table = relation.Replace("\"", "", StringComparison.Ordinal);
        var named = db.LeveeSchemaName() is "public" ? "" : $", schema: \"{db.LeveeSchemaName()}\"";
        var levees = policies.Select(p => p.Name).Where(LeveeSchema.LeveePolicies.Contains).Order(StringComparer.Ordinal).ToList();
        switch (levees)
        {
            case ["levee_partition_write"]:
                return ([$"levee_partition_write without its levee_partition_read: EnableScopePartitionReadOnly(\"{table}\", \"<YourPartitionColumn>\"{named}) again"], []);
            case ["levee_parent_write"]:
                return ([$"levee_parent_write without its levee_parent_read: EnableScopeParentIsolation(\"{table}\", \"<YourParentColumn>\"{named}) again"], []);
            case ["levee_parent_member_write"]:
                return ([$"levee_parent_member_write without its levee_parent_read: EnableScopeParentWrites(\"{table}\", \"<YourParentColumn>\"{named}) again"], []);
        }
        string[][] installed = [["levee_scope"], ["levee_partition_read", "levee_partition_write"], ["levee_parent_read", "levee_parent_write"],
            ["levee_parent_member_write", "levee_parent_read"]];
        if (!installed.Any(one => one.SequenceEqual(levees, StringComparer.Ordinal)))
        {
            return ([$"{string.Join(", ", levees)} together"], []);
        }
        var unkeyed = policies.Where(p => p is { Name: "levee_scope" or "levee_partition_read" or "levee_parent_read", Types: [var type] } && !IsKeyType(type)).ToList();
        if (unkeyed.Count > 0)
        {
            return ([], [.. unkeyed.Select(p => Unkeyed(p, relation, table, named))]);
        }
        bool Writes(string name) => policies.Any(p => p.Name == name && Is(p, "*", WritesPredicate, [], platform));
        bool MembersWrite(string column, string printed, string type) =>
            policies.Any(p => p.Name == "levee_parent_member_write" && Is(p, "*", Keyed(printed, type, Writer), [column], platform, writer));
        return ([.. policies.Where(p => p switch
        {
            { Name: "levee_scope", Columns: [var column], Printed: [var printed], Types: [var type] } =>
                !Is(p, "*", Keyed(printed, type, Scope), [column], platform, scope) && !Is(p, "*", Keyed(printed, type, Partition), [column], platform, scope),
            { Name: "levee_partition_read", Columns: [var column], Printed: [var printed], Types: [var type] } =>
                !Is(p, "r", Keyed(printed, type, Partition), [column], platform, scope) || !Writes("levee_partition_write"),
            { Name: "levee_parent_read", Columns: [var column], Printed: [var printed], Types: [var type] } =>
                !Is(p, "r", Keyed(printed, type, Parent), [column], platform, parent) || !(Writes("levee_parent_write") || MembersWrite(column, printed, type)),
            { Name: "levee_scope" or "levee_partition_read" or "levee_parent_read" } => true,
            _ => false,
        }).Select(p => p.Name)], []);
    }

    private static bool IsKeyType(string type) => LeveeSchema.KeyTypes.Contains(type.Split('(')[0], StringComparer.Ordinal);

    /// <summary>
    /// The migration that moves a policy keyed by a column of no key's type: Postgres alters no column a policy reads, and no
    /// installer takes the column until it's a key's. The installer is named only where the policy is the one it wrote before
    /// 0.15.0, the key cast to a type of the app's choosing.
    /// </summary>
    private static string Unkeyed(Policy p, string relation, string table, string named)
    {
        bool Was(string key, string command)
        {
            var cast = $"(levee_platform() OR ({p.Printed[0]} = (NULLIF({key}, ''::text))::";
            return p.Command == command && p.Using is { } u && p.Check == (command == "*" ? u : null) && u.StartsWith(cast, StringComparison.Ordinal)
                && System.Text.RegularExpressions.Regex.IsMatch(u[cast.Length..], @"^[a-z ]+(\([0-9, ]+\))?\)\)$");
        }
        var installer = p.Name switch
        {
            "levee_scope" when Was(Scope, "*") => "EnableScopeIsolation",
            "levee_scope" when Was(Partition, "*") => "EnableScopePartitionIsolation",
            "levee_partition_read" when Was(Partition, "r") => "EnableScopePartitionReadOnly",
            "levee_parent_read" when Was(Once(Parent), "r") => "EnableScopeParentIsolation",
            _ => null,
        };
        // A type that keeps each owner one value: bigint only where a number is a whole one.
        var (to, where) = p.Numbers[0] ? ("bigint", " where every value is a whole number in its range (else text, one spelling per owner)")
            : ("text", " in one spelling per owner");
        // A parent's column has its mapping's type, so neither moves alone, and the mapping is made again in the type both moved to.
        var parent = p.Name == "levee_parent_read";
        return $"{table}.{p.Columns[0]} {p.Types[0]} ({p.Name}): drop policy if exists {p.Name} on {relation}; alter table {relation} alter column {p.Printed[0]} type {to} "
            + $"using {p.Printed[0]}::{to}{where}"
            + (parent ? ", and the parent mapping's parent column, where one is declared, to the same type, with every other table named here that reads it, "
                + "each policy dropped and each column moved before any installer runs" : "") + "; "
            + (installer is null ? "the installer it was isolated with" : $"migrationBuilder.{installer}(\"{table}\", \"{p.Columns[0]}\"{named})")
            + (parent ? $", then, once for them all, migrationBuilder.EnableScopeParents(\"<YourParentsTable>\", \"<YourPartitionColumn>\", \"<YourParentColumn>\"{named})" : "")
            + (parent ? ", each call" : ", the call") + " taken out of the migration that made it before";
    }

    private static async Task<(string? Problem, List<Policy> Policies, long Platform, long Scope, long Parent, long Writer)> ReadAsync(DbContext db, string relation, CancellationToken ct,
        long? oid = null)
    {
        var levee = db.LeveeSchemaName();
        await using var command = db.Database.GetDbConnection().CreateCommand();
        command.Transaction = db.Database.CurrentTransaction?.GetDbTransaction();
        // Its first statement sets how names print for the rest of this transaction, or of this batch outside one, so a
        // session quoting every identifier prints the predicates as Levee's installers are compared with.
        command.CommandText = """
            select pg_catalog.set_config('quote_all_identifiers', 'off', true);
            select c.relrowsecurity and c.relforcerowsecurity, pg_catalog.quote_ident(@levee),
              coalesce(pg_catalog.to_regprocedure(pg_catalog.quote_ident(@levee) || '.levee_platform()')::oid::int8, 0),
              coalesce(pg_catalog.to_regprocedure(pg_catalog.quote_ident(@levee) || '.levee_scope()')::oid::int8, 0),
              coalesce(pg_catalog.to_regprocedure(pg_catalog.quote_ident(@levee) || '.levee_parent()')::oid::int8, 0),
              coalesce(pg_catalog.to_regprocedure(pg_catalog.quote_ident(@levee) || '.levee_parent_writer()')::oid::int8, 0)
            from pg_catalog.pg_class c where c.oid = coalesce(@oid, pg_catalog.to_regclass(@relation));
            select p.polname::text, p.polcmd::text, p.polpermissive, p.polroles = '{0}'::oid[],
              not exists (select 1 from pg_catalog.pg_depend d where d.classid = 'pg_catalog.pg_policy'::regclass and d.objid = p.oid
                and not (d.refclassid = 'pg_catalog.pg_proc'::regclass or (d.refclassid = 'pg_catalog.pg_class'::regclass and d.refobjid = p.polrelid))),
              pg_catalog.pg_get_expr(p.polqual, p.polrelid), pg_catalog.pg_get_expr(p.polwithcheck, p.polrelid),
              -- Each dependency is recorded once per predicate: USING's and WITH CHECK's.
              coalesce(c.names, '{}'), coalesce(c.printed, '{}'), coalesce(c.types, '{}'),
              array(select distinct d.refobjid::int8 from pg_catalog.pg_depend d
                    where d.classid = 'pg_catalog.pg_policy'::regclass and d.objid = p.oid and d.refclassid = 'pg_catalog.pg_proc'::regclass order by 1),
              coalesce(c.numbers, '{}')
            from pg_catalog.pg_policy p
            left join lateral (
              select array_agg(a.attname::text order by a.attname) as names, array_agg(pg_catalog.quote_ident(a.attname) order by a.attname) as printed,
                array_agg(pg_catalog.format_type(a.atttypid, a.atttypmod) order by a.attname) as types,
                array_agg(t.typcategory = 'N' order by a.attname) as numbers
              from pg_catalog.pg_attribute a join pg_catalog.pg_type t on t.oid = a.atttypid
              where a.attrelid = p.polrelid and a.attnum in (select d.refobjsubid from pg_catalog.pg_depend d
                where d.classid = 'pg_catalog.pg_policy'::regclass and d.objid = p.oid and d.refclassid = 'pg_catalog.pg_class'::regclass and d.refobjsubid > 0)
            ) c on true
            where p.polrelid = coalesce(@oid, pg_catalog.to_regclass(@relation)) order by 1;
            """;
        command.Parameters.Add(new NpgsqlParameter<string>("levee", levee));
        command.Parameters.Add(new NpgsqlParameter<string>("relation", relation));
        // A table a view reaches in a schema the role can't name is found by its oid alone.
        command.Parameters.Add(new NpgsqlParameter("oid", NpgsqlTypes.NpgsqlDbType.Oid) { Value = oid is { } known ? (uint)known : DBNull.Value });
        await using var reader = await command.ExecuteReaderAsync(ct);
        await reader.NextResultAsync(ct);
        if (!await reader.ReadAsync(ct))
        {
            return ("it isn't found where the transaction resolves names", [], 0, 0, 0, 0);
        }
        if (!reader.GetBoolean(0))
        {
            return ("its row-level security isn't on and forced", [], 0, 0, 0, 0);
        }
        // As Postgres prints an identifier in an expression: quoted only where it must be.
        var quoted = reader.GetString(1);
        var (platform, scope, parent, writer) = (reader.GetInt64(2), reader.GetInt64(3), reader.GetInt64(4), reader.GetInt64(5));
        await reader.NextResultAsync(ct);
        var policies = new List<Policy>();
        while (await reader.ReadAsync(ct))
        {
            policies.Add(new(reader.GetString(0), reader.GetString(1), reader.GetBoolean(2), reader.GetBoolean(3), reader.GetBoolean(4),
                await reader.IsDBNullAsync(5, ct) ? null : Unqualified(reader.GetString(5), quoted),
                await reader.IsDBNullAsync(6, ct) ? null : Unqualified(reader.GetString(6), quoted),
                reader.GetFieldValue<string[]>(7), reader.GetFieldValue<string[]>(8), reader.GetFieldValue<string[]>(9), reader.GetFieldValue<long[]>(10),
                reader.GetFieldValue<bool[]>(11)));
        }
        return (null, policies, platform, scope, parent, writer);
    }

    private static readonly string[] WritesPredicate = ["levee_platform()", Once("levee_platform()")];
    private const string Scope = "levee_scope()";
    private const string Partition = "split_part(levee_scope(), ':'::text, 1)";
    private const string Parent = "levee_parent()";
    private const string Writer = "levee_parent_writer()";

    /// <summary>
    /// A call of Levee's read once a statement, as Postgres prints it in a scalar subquery: an InitPlan, where the bare call
    /// in a policy is evaluated again for each row it filters.
    /// </summary>
    private static string Once(string call) => $"( SELECT {call} AS {call[..call.IndexOf('(', StringComparison.Ordinal)]})";

    /// <summary>
    /// The key a policy compares its owner with, under "C": empty is none. Read once, the whole key is the scalar subquery;
    /// otherwise the parent's alone is (its installer has always read it so), the scope's a bare call.
    /// </summary>
    private static string Key(string key, bool once) => once
        ? $"(( SELECT NULLIF({key}, ''::text) AS \"nullif\") COLLATE \"C\")"
        : $"(NULLIF({(key is Parent or Writer ? Once(key) : key)}, ''::text) COLLATE \"C\")";

    // A policy for every command checks a write as it reads (its WITH CHECK its USING); a read's has none.
    private static bool Is(Policy p, string command, IReadOnlyCollection<string> @using, string[] columns, params long[] functions) =>
        p.Command == command && p.Permissive && p.Public && p.Plain && p.Using is { } predicate && @using.Contains(predicate)
        && p.Check == (command == "*" ? predicate : null)
        && p.Columns.SequenceEqual(columns, StringComparer.Ordinal) && p.Functions.Order().SequenceEqual(functions.Order());

    private static (RootIsolation?, string) Judge(List<Policy> policies, long platform, long scope, long parent, long writer, bool platformOnly)
    {
        var names = string.Join(", ", policies.Select(p => p.Name));
        const string Before = " (one from before 0.15.0, comparing its key through a cast or its column's collation, is moved by UpgradeLeveeSchema)";
        switch (policies)
        {
            case [{ Name: "levee_scope", Columns: [var column], Printed: [var printed], Types: [var type] } only]:
                return Is(only, "*", Keyed(printed, type, Scope), [column], platform, scope) ? (new(RootLevel.Scope, column, false, type), "")
                    : Is(only, "*", Keyed(printed, type, Partition), [column], platform, scope) ? (new(RootLevel.Partition, column, false, type), "")
                    : (null, "its levee_scope policy isn't the one EnableScopeIsolation, EnableScopePartitionIsolation or EnableDeclaredIsolation writes" + Before);
            case [{ Name: "levee_parent_read", Columns: [var column], Printed: [var printed], Types: [var type] } read, { Name: "levee_parent_write" } write]:
                return Is(read, "r", Keyed(printed, type, Parent), [column], platform, parent) && Is(write, "*", WritesPredicate, [], platform)
                    ? (new(RootLevel.Parent, column, true, type), "")
                    : (null, "its levee_parent_read and levee_parent_write policies aren't the ones EnableScopeParentIsolation writes" + Before);
            // Its members write it at the parent's level, the rows of the parent each one's membership pins, by the column it's read by.
            case [{ Name: "levee_parent_member_write" } write, { Name: "levee_parent_read", Columns: [var column], Printed: [var printed], Types: [var type] } read]:
                return writer != 0 && Is(read, "r", Keyed(printed, type, Parent), [column], platform, parent) && Is(write, "*", Keyed(printed, type, Writer), [column], platform, writer)
                    ? (new(RootLevel.Parent, column, false, type), "")
                    : (null, "its levee_parent_read and levee_parent_member_write policies aren't the ones EnableScopeParentWrites writes, on one column");
            // Bound as a partition's root is, its writes the platform's: no fill kept for everyone takes it as the platform's.
            case [{ Name: "levee_partition_read", Columns: [var column], Printed: [var printed], Types: [var type] } read, { Name: "levee_partition_write" } write]:
                return Is(read, "r", Keyed(printed, type, Partition), [column], platform, scope) && Is(write, "*", WritesPredicate, [], platform)
                    ? (new(RootLevel.Partition, column, true, type), "")
                    : (null, "its levee_partition_read and levee_partition_write policies aren't the ones EnableScopePartitionReadOnly writes" + Before);
            case [{ Name: "levee_shared_read" } read, { Name: "levee_shared_write" } write]:
                return Is(read, "r", ["true"], []) && Is(write, "*", WritesPredicate, [], platform)
                    ? (new(RootLevel.Platform, null, true), "")
                    : (null, "its levee_shared_read and levee_shared_write policies aren't the ones ShareAcrossScopes writes");
            case [{ Name: "levee_platform_only" } only] when platformOnly:
                return Is(only, "*", WritesPredicate, [], platform)
                    ? (new(RootLevel.Platform, null, true), "")
                    : (null, "its levee_platform_only policy isn't the one EnablePlatformOnly writes");
            default:
                return (null, policies.Count == 0 ? "it has no policy" : $"its policies ({names}) aren't one of Levee's isolations");
        }
    }

    /// <summary>
    /// The predicate <see cref="LeveeSchema.Keyed"/> writes for an owner column of <paramref name="type"/>, as Postgres prints it:
    /// the column's own text (a text column's needs no cast) equal to the key under "C"; and the same with each of Levee's
    /// calls read once a statement, each whole. None for a type outside <see cref="LeveeSchema.KeyTypes"/>, whose text isn't one
    /// spelling of each value.
    /// </summary>
    private static string[] Keyed(string column, string type, string key)
    {
        if (!IsKeyType(type))
        {
            return [];
        }
        var owner = type == "text" ? column : $"({column})::text";
        return [$"(levee_platform() OR ({owner} = {Key(key, once: false)}))", $"({Once("levee_platform()")} OR ({owner} = {Key(key, once: true)}))"];
    }

    /// <summary>The predicate with Levee's schema left off its functions, as Postgres prints them when it's on the search path; the dependencies say which functions they are.</summary>
    private static string Unqualified(string predicate, string levee) => predicate.Replace($"{levee}.levee_", "levee_", StringComparison.Ordinal);
}
