namespace Levee.Docs.Tests;

/// <summary>
/// Levee's SQL changes Oxbow's queue through Oxbow's own functions alone: a hand-written insert, update or delete of its job
/// table, or a notification on its channels, is refused here, naming its line and its fix.
/// </summary>
public sealed class OxbowWritesTests
{
    [Fact]
    public void No_sql_of_levees_writes_oxbows_job_table_or_names_its_channels()
    {
        var found = OxbowWrites.InRepo();

        Assert.True(found.Count == 0, string.Join("\n", found));
    }

    [Fact]
    public void Every_exception_is_still_where_it_says_once()
    {
        var stale = OxbowWrites.Excepted.Keys
            .Where(e => OxbowWrites.Find(e.Path, File.Exists(Repo.Path(e.Path)) ? Repo.Read(e.Path) : "")
                .Count(f => f.Statement.StartsWith(e.Statement, StringComparison.Ordinal)) != 1)
            .Select(e => $"{e.Path} no longer holds '{e.Statement}' exactly once: correct OxbowWrites.Excepted.");

        Assert.Empty(stale);
    }

    [Fact]
    public void A_write_or_a_channel_however_its_sql_is_put_together_is_refused_at_its_line()
    {
        const string Source = """""
            internal static class Hand
            {
                public static string Cancel(string prefix) => $"""
                    perform pg_notify('public.{prefix}control', json_build_object('job_id', job)::text);
                    update public.{prefix}job j set state = 'cancelled' where j.id = job;
                    """;

                public static string Retry(string prefix) => $$"""
                    update public.{{prefix}}job set state = 'available' where id = p_job;
                    """;

                public static string Wake(OxbowOptions oxbow) => $"{oxbow.Schema}.{oxbow.TablePrefix}insert";

                public const string Enqueue = """
                    execute format('insert into %s (kind, args, queue) values ($1, $2, $3)', p_jobs) using kind, args, queue;
                    """;

                public static string Stamp(string table) => $"update {table} set metadata = metadata || @by where id = @id";

                public const string Removed = "delete from oxbow_job where id = $1";
            }
            """"";

        var found = OxbowWrites.Find("src/Levee.Sample/Hand.cs", Source).ToList();

        Assert.Equal([(OxbowWrites.Channel, 4), (OxbowWrites.Write, 5), (OxbowWrites.Write, 9), (OxbowWrites.Channel, 12), (OxbowWrites.Write, 15),
            (OxbowWrites.Write, 18), (OxbowWrites.Write, 20)], found.Select(f => (f.Shape, f.Line)));
        Assert.All(found, f => Assert.Contains("Fix: call Oxbow's function for the change", f.ToString(), StringComparison.Ordinal));
        Assert.Equal("update {table} set metadata", found[5].Statement);
    }

    [Fact]
    public void A_read_a_policy_a_trigger_a_grant_a_call_of_oxbows_functions_or_levees_own_notification_is_not()
    {
        const string Source = """""
            internal static class Kept
            {
                public static string Guard(string prefix) => $"""
                    alter table public.{prefix}job add column if not exists levee_enqueued_in xid8;
                    create trigger levee_oxbow_enqueue before insert on public.{prefix}job for each row execute function public.levee_{prefix}enqueue();
                    create policy levee_oxbow_enqueue on public.{prefix}job for insert to app with check (true);
                    grant insert (args, kind) on public.{prefix}job to app;
                    grant update (kind) on public.{prefix}job to app;
                    select j.id from public.{prefix}job j where j.id = job for no key update;
                    -- update public.{prefix}job is Oxbow's to write
                    return public.{prefix}job_cancel(job);
                    """;

                public static string Enqueue(string table) =>
                    $"execute (select format('select %I.%I($1, $2, $3, $4)', n.nspname, c.relname || '_insert') from pg_class c where c.oid = {table})";

                public const string Wake = "select pg_notify($1, $2)";

                public const string Signal = "select pg_notify('levee_signals', $1)";

                public const string Message = "Oxbow's insert names the columns the app's role inserts";
            }
            """"";

        Assert.Empty(OxbowWrites.Find("src/Levee.Sample/Kept.cs", Source));
    }
}
