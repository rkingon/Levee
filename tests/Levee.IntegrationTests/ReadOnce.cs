namespace Levee.IntegrationTests;

/// <summary>
/// Levee's policies with each of its calls in a scalar subquery, read once a statement rather than once a row: the form a
/// later Tool's installers write, which every reader of a policy proves beside the form they write today.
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
