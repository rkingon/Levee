namespace Levee.IntegrationTests;

/// <summary>
/// Levee's policies with each of its calls in a scalar subquery, read once a statement rather than once a row: what its
/// installers write since 0.18.0.
/// </summary>
internal static class ReadOnce
{
    public const string Platform = "(select public.levee_platform())";
    public const string Scope = "public.levee_scope()";
    public const string Partition = "split_part(public.levee_scope(), ':', 1)";
    public const string Parent = "public.levee_parent()";

    public static string Keyed(string column, string key) => $"({column})::text operator(pg_catalog.=) (select nullif({key}, '')) collate pg_catalog.\"C\"";

    public static string Owns(string column, string key) => $"{Platform} or {Keyed(column, key)}";

    public static string Holder(string column) => $"(select public.levee_holders_any()) or {column} is null or {Keyed(column, "public.levee_holder()")}";

    public static string Alter(string policy, string table, string predicate, bool check = true) =>
        $"alter policy {policy} on {table} using ({predicate}){(check ? $" with check ({predicate})" : "")};";
}

/// <summary>
/// Levee's policies as its installers wrote them from 0.15.0 to 0.17.2, each call evaluated again for each row (a parent's
/// alone in a subquery): what every reader of a policy still proves, and what <c>UpgradeLeveeSchema</c> moves to <see cref="ReadOnce"/>.
/// </summary>
internal static class Bare
{
    public const string Platform = "public.levee_platform()";
    public const string Scope = "public.levee_scope()";
    public const string Partition = "split_part(public.levee_scope(), ':', 1)";
    public const string Parent = "(select public.levee_parent())";

    public static string Keyed(string column, string key) => $"({column})::text operator(pg_catalog.=) nullif({key}, '') collate pg_catalog.\"C\"";

    public static string Owns(string column, string key) => $"{Platform} or {Keyed(column, key)}";

    public static string Holder(string column) => $"public.levee_holders_any() or {column} is null or {Keyed(column, "public.levee_holder()")}";

    public static string Alter(string policy, string table, string predicate, bool check = true) => ReadOnce.Alter(policy, table, predicate, check);
}
