using System.Text.RegularExpressions;
using Levee.EntityFrameworkCore;

namespace Levee.Cli;

/// <summary><c>dotnet levee db</c>: the SQL the schema's owner runs. Printed, never applied: migrations are the app's.</summary>
internal static partial class Db
{
    public const string Command = "db";

    public static void Run(Args args, string directory, TextWriter output)
    {
        var schema = Identifier(args.Option("schema") ?? "public", "schema");
        switch (args.Positional(0, "schema, leads, jobs-guard, roles, isolate, share, child, grants, drain or replay"))
        {
            case "leads":
                var app = DevDatabase.Read(directory);
                if (app.LeadsConditional)
                {
                    throw new CliException("The app's composition declares its credential leads on a condition (#if, a branch, a loop, ?, &&, a catch, an earlier "
                        + "return), so they depend on how the Host runs, while the database holds one set and a Host with others doesn't start; db leads prints "
                        + "none rather than one environment's. Fix: declare them unconditionally, the same in every environment, in the lambda AddLeveeOperations "
                        + "is passed: o.CredentialLeads(<YourApp>Credentials.Leads).");
                }
                if (app.Leads is null && !app.LeadsDeclared)
                {
                    throw new CliException("The app's composition declares no credential leads, so there are none to write. "
                        + "Fix: where it issues or reads API keys or registered clients (Levee.ApiAccess, referenced from the Adapter project that declares "
                        + "the app's context), declare o.CredentialLeads(<YourApp>Credentials.Leads) in AddLeveeOperations.");
                }
                var leads = app.Leads
                    ?? throw new CliException("The app's composition declares no credential leads dev can read, so it prints none rather than a guess: one "
                        + "o.CredentialLeads(<YourApp>Credentials.Leads) in AddLeveeOperations where it composes, its property in a project the composition references, or the leads "
                        + "in the call, each a plain literal (a migration's LeveeSchema.CredentialLeads is never read as the app's). Fix: declare them so, or write "
                        + "them in an owner's migration as literals, migrationBuilder.Sql(LeveeSchema.CredentialLeads(new CredentialLeads { ApiKeys = new(\"<your-lead>_\") })).");
                try
                {
                    output.WriteLine(LeveeSchema.CredentialLeads(leads, schema));
                }
                catch (ArgumentException refused)
                {
                    throw new CliException(refused.Message);
                }
                return;
            case "schema":
                output.WriteLine("-- Levee: scope functions and the audit");
                output.WriteLine(LeveeSchema.Create(schema));
                if (args.Flag("jobs"))
                {
                    output.WriteLine(OxbowSql.Create(schema));
                }
                return;
            case "jobs-guard":
                output.WriteLine(OxbowSql.Upgrade(schema));
                return;
            case "roles":
                var made = new[] { Identifier(args.Positional(1, "the app's role"), "role") }
                    .Concat(args.Option("jobs-role") is { } worker ? [Identifier(worker, "role")] : []).ToArray();
                output.WriteLine(LeveeSchema.Roles(made));
                return;
            case "isolate":
                if (args.Flag("read-only") && (!args.Flag("partition") || args.Flag("parent")))
                {
                    throw new CliException("--read-only is a partition's: dotnet levee db isolate <table> <column> --partition --read-only, read by every scope of "
                        + "the partition and written by the platform alone. A parent's rows (--parent) are written by the platform already.");
                }
                if (args.Flag("members-write") && !args.Flag("parent"))
                {
                    throw new CliException("--members-write is a parent's: dotnet levee db isolate <table> <column> --parent --members-write, written by a member's "
                        + "write at the parent's level (Level = ScopeLevel.Parent) and by the platform.");
                }
                if (args.Option("type") is not null)
                {
                    throw new CliException("--type is gone: every isolation compares the column's own text with the key, whatever its type, so two spellings of one key "
                        + "('01' and '1', a uuid's case) never reach the same rows. Drop it: dotnet levee db isolate <table> <column>.");
                }
                var isolate = args.Flag("members-write") ? LeveeSchema.ParentWrites
                    : args.Flag("parent") ? LeveeSchema.ParentIsolation
                    : args.Flag("read-only") ? LeveeSchema.PartitionReadOnly
                    : args.Flag("partition") ? (Func<string, string, string, string>)LeveeSchema.PartitionIsolation : LeveeSchema.Isolation;
                output.WriteLine(isolate(
                    Table(args.Positional(1, "the table"), schema),
                    Name(args.Positional(2, "the scope column"), "column"),
                    schema));
                return;
            case "parents":
                output.WriteLine(LeveeSchema.ScopeParents(
                    Table(args.Positional(1, "the table"), schema),
                    Name(args.Positional(2, "the partition column"), "column"),
                    Name(args.Positional(3, "the parent column"), "column"),
                    schema));
                return;
            case "share":
                output.WriteLine(LeveeSchema.Shared(Table(args.Positional(1, "the table"), schema), schema));
                return;
            case "platform":
                output.WriteLine(LeveeSchema.PlatformOnly(Table(args.Positional(1, "the table"), schema), schema));
                return;
            case "child":
                output.WriteLine(LeveeSchema.ChildOf(
                    Table(args.Positional(1, "the child table"), schema),
                    Name(args.Positional(2, "the child's key to its root"), "column"),
                    Table(args.Positional(3, "the root's table"), schema),
                    Name(args.Positional(4, "the root's key"), "column"),
                    Name(args.Positional(5, "the scope column"), "column")));
                return;
            case "grants":
                var role = Identifier(args.Positional(1, "the app's role"), "role");
                var jobs = args.Option("jobs-role") is { } named ? Identifier(named, "role") : null;
                if (args.Flag("jobs") && jobs is null)
                {
                    throw new CliException("Jobs are worked by a role of their own: --jobs-role <jobs_role>, a login that isn't the app's.");
                }
                if (jobs == role)
                {
                    throw new CliException($"{role} can't be both: the app's role only enqueues, and the jobs role works the queue. Fix: a login of its own for --jobs-role.");
                }
                // One statement, so Levee's and Oxbow's grants hold together or not at all, standalone or in a caller's transaction.
                // Oxbow's tables are in public whatever the app's schema is.
                string? queue;
                try
                {
                    queue = jobs is null ? null : OxbowSql.Granted(role, jobs, schema);
                }
                catch (ArgumentException refused)
                {
                    throw new CliException(refused.Message[..refused.Message.LastIndexOf(" (Parameter", StringComparison.Ordinal)]);
                }
                output.WriteLine(LeveeSchema.Grants(role, schema, queue));
                return;
            case "drain":
                // After the app's grants: the audit, every scope's, and the drains' cursors, to a role of their own.
                output.WriteLine(LeveeSchema.DrainGrants(Identifier(args.Positional(1, "the drains' role"), "role"), schema));
                return;
            case "replay":
                // Every option but these refused: a mistyped --event mustn't widen the request to every rejection the drain has.
                var drain = args.Positional(1, "the drain");
                var stray = args.Count > 2 ? args.Positionals(2)[0] : args.Named.FirstOrDefault(n => n is not ("event" or "schema")) is { } option ? $"--{option}" : null;
                if (stray is not null)
                {
                    throw new CliException($"dotnet levee db replay takes the drain, then --event ID for each event and --schema S, not {stray}.");
                }
                var events = args.Options("event");
                output.WriteLine(LeveeSchema.ReplayRejected(drain, events.Count == 0 ? null : events, schema));
                return;
            case var other:
                throw new CliException($"There's no db command {other}: schema, jobs-guard, roles, isolate, share, child, grants, drain or replay.");
        }
    }

    /// <summary>The table qualified: by its own schema when it names one (billing.invoices), else by Levee's.</summary>
    private static string Table(string value, string schema) => value.Split('.') switch
    {
        [var table] => $"{schema}.{Name(table, "table")}",
        [var own, var table] => $"{Name(own, "schema")}.{Name(table, "table")}",
        _ => throw new CliException($"'{value}' isn't a table name: table, or schema.table."),
    };

    private static string Identifier(string value, string what) =>
        SqlName().IsMatch(value) ? value : throw new CliException($"'{value}' isn't a {what} name: lowercase letters, digits and underscores.");

    /// <summary>A table's or column's name as the model maps it, case kept: Levee quotes it (Invoices, TenantId).</summary>
    private static string Name(string value, string what) =>
        ModelName().IsMatch(value) ? value : throw new CliException(
            $"'{value}' isn't a {what} name: letters, digits and underscores. Fix: pass it as the model maps it, unquoted, its case kept (Invoices TenantId).");

    [GeneratedRegex("^[a-z_][a-z0-9_]{0,62}$")]
    private static partial Regex SqlName();

    [GeneratedRegex(@"^[\p{L}_][\p{L}\p{Nd}_]*\z")]
    private static partial Regex ModelName();
}
