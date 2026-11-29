using Oxbow;

namespace Levee;

/// <summary>
/// Oxbow's tables and grants as Levee's owner runs them: one definition, compiled into <c>dotnet levee db</c>, into
/// Levee.Testing and into Levee.Oxbow, so a test's database is granted what the printed grants give and the start checks
/// hold the app to the same.
/// </summary>
/// <remarks>
/// Two roles reach the queue. The app's runtime role only enqueues, in its operation's transaction: it sees and changes
/// only the jobs that transaction inserted, each naming the caller and scope the unit of work set, so its SQL can neither
/// read another tenant's queued work nor queue work that runs as someone else. The jobs role works the queue (Oxbow's
/// worker) and reaches nothing of the app's.
/// </remarks>
internal static class OxbowSql
{
    /// <summary>Who enqueued a job, in its metadata: what the insert policy holds to the transaction's caller, and the worker to the job's args.</summary>
    public const string EnqueuedBy = "levee:by";

    /// <summary>A job's place in its insert, for the trigger to name a duplicate the inserting role may not see.</summary>
    public const string Mark = "levee:enqueue";

    /// <summary>Where the trigger leaves, for the transaction alone, each duplicate it skipped: <c>mark=id;</c>.</summary>
    public const string Skipped = "levee.oxbow_skipped";

    /// <summary>The SQLSTATE <c>levee_oxbow_hold_attempt</c> raises for an attempt that's no longer the one running.</summary>
    public const string Superseded = "LVJ01";

    // The unit of work's own settings, beside levee.scope and levee.platform: the caller it runs as.
    public const string SubjectSetting = "levee.subject";
    public const string SystemSetting = "levee.system";
    public const string CallerScopeSetting = "levee.caller_scope";

    /// <summary>Oxbow's tables, then <see cref="Guard"/>: what <c>dotnet levee db schema --jobs</c> installs.</summary>
    public static string Sql =>
        string.Join("\n", OxbowSchema.GetMigrations(0).Select(m => $"-- Oxbow schema version {m.Version}\n{m.Sql}")) + "\n" + Guard;

    /// <summary>
    /// What holds the app's role to enqueuing, on Oxbow's installed tables, as the owner: after Oxbow's migrations, wherever
    /// they run (<c>dotnet levee db schema --jobs</c>, the app's own migrations). Safe to run again, so an install from before
    /// it is brought up to date by running it alone (<c>dotnet levee db jobs-guard</c>). Row-level security on the queue is
    /// never forced: its owner, and the functions it owns, see every job.
    /// </summary>
    public static string Guard { get; } = $"""
        -- Levee: the app's role enqueues, and sees only what its own transaction enqueued
        alter table public.oxbow_job add column if not exists levee_enqueued_in xid8;
        alter table public.oxbow_job alter column levee_enqueued_in set default pg_current_xact_id();
        alter table public.oxbow_job enable row level security;
        alter table public.oxbow_job no force row level security;

        -- The live job a unique insert meets, by its key or, queued before Levee partitioned keys, by the key Oxbow computed.
        -- The lock makes a concurrent insert of the same key wait, then find the first once it commits.
        create or replace function public.levee_oxbow_live_job(key bytea, computed bytea) returns bigint
          language plpgsql security definer set search_path = pg_catalog, public as $$
          begin
            perform pg_advisory_xact_lock(1818588773, hashtext(encode(key, 'hex')));
            return (select id from public.oxbow_job
                    where (unique_key = key or (unique_key = computed and not metadata ? '{EnqueuedBy}'))
                      and unique_states is not null and public.oxbow_job_state_in_bitmask(unique_states, state)
                    order by unique_key = key desc
                    limit 1);
          end $$;
        revoke all on function public.levee_oxbow_live_job(bytea, bytea) from public;

        -- As the owner, on every insert. A unique key is partitioned by who enqueued it, so one caller's key never meets
        -- another's job. For an enqueue the insert policy admits (the caller the unit of work set), a live duplicate its own
        -- transaction didn't insert is skipped, its id left for Levee's insert middleware: one of the caller's own jobs, since
        -- the key names them. Anything else goes on to Oxbow's ON CONFLICT and the policy, revealing nothing first.
        create or replace function public.levee_oxbow_enqueue() returns trigger
          language plpgsql security definer set search_path = pg_catalog, public as $$
          declare
            mark text := NEW.metadata ->> '{Mark}';
            computed bytea := NEW.unique_key;
            live bigint;
          begin
            if mark is not null then
              NEW.metadata := NEW.metadata - '{Mark}';
            end if;
            if NEW.unique_key is not null and NEW.metadata ? '{EnqueuedBy}' then
              NEW.unique_key := sha256(NEW.unique_key || convert_to(jsonb_build_array(NEW.metadata -> '{EnqueuedBy}' -> 'subject',
                NEW.metadata -> '{EnqueuedBy}' -> 'system', NEW.metadata -> '{EnqueuedBy}' -> 'scope', NEW.metadata -> '{EnqueuedBy}' -> 'unscoped')::text, 'UTF8'));
            end if;
            if not coalesce(public.levee_oxbow_enqueues(NEW.kind, NEW.args, NEW.metadata), false) then
              -- One the policy refuses meets no job on its way there, so its refusal reads the same whatever is queued. The
              -- jobs role's and the owner's own inserts (no stamp, no caller set) keep their key.
              if NEW.metadata ? '{EnqueuedBy}' or current_setting('{SubjectSetting}', true) is not null then
                NEW.unique_key := null;
              end if;
              return NEW;
            end if;
            if NEW.unique_key is null or NEW.unique_states is null then
              return NEW;
            end if;
            live := public.levee_oxbow_live_job(NEW.unique_key, computed);
            if live is null
               or exists (select 1 from public.oxbow_job where id = live and unique_key = NEW.unique_key and levee_enqueued_in = pg_current_xact_id()) then
              return NEW;
            end if;
            if mark is null then
              raise exception 'A live job with this unique key exists, and this role can''t see it to return it'
                using errcode = 'unique_violation', hint = 'Enqueue through Levee''s IJobs, which names the duplicate.';
            end if;
            perform set_config('{Skipped}', coalesce(current_setting('{Skipped}', true), '') || mark || '=' || live || ';', true);
            return null;
          end $$;
        revoke all on function public.levee_oxbow_enqueue() from public;
        drop trigger if exists levee_oxbow_enqueue on public.oxbow_job;
        create trigger levee_oxbow_enqueue before insert on public.oxbow_job for each row execute function public.levee_oxbow_enqueue();

        -- A process's write, held to its attempt in the write's own transaction: the share lock lasts as that transaction does,
        -- and the rescuer and the completer wait on it. Raises {Superseded} when the attempt is no longer the one running.
        create or replace function public.levee_oxbow_hold_attempt(job bigint, attempted timestamptz) returns void
          language plpgsql security definer set search_path = pg_catalog, public as $$
          begin
            perform 1 from public.oxbow_job where id = job and state = 'running' and attempted_at = attempted for share;
            if not found then
              raise exception 'Job %''s attempt from % is no longer the one running', job, attempted using errcode = '{Superseded}';
            end if;
          end $$;
        revoke all on function public.levee_oxbow_hold_attempt(bigint, timestamptz) from public;
        """;

    /// <summary>The columns of <c>oxbow_job</c> Oxbow's insert names: the app's role inserts these, and no others.</summary>
    public static readonly string[] InsertColumns = ["args", "kind", "max_attempts", "metadata", "priority", "queue", "scheduled_at", "state",
        "tags", "unique_key", "unique_states", "batch_id", "sequence_key", "sequence_continue_on", "partition_key"];

    /// <summary>
    /// The app's role's grants on Oxbow's queue, run after Levee's (which reset the role to its allow-list): enqueue, and see
    /// only what its own transaction enqueued. Then the jobs role's: Oxbow's own, which work the queue. One statement with
    /// Levee's, so they hold together or not at all.
    /// </summary>
    /// <remarks><paramref name="schema"/> is where Levee's functions are, which the insert policy reads.</remarks>
    public static string Grants(string app, string jobs, string schema = "public") => $"""
        -- What the app's role may enqueue: one of Levee's kinds, naming as who enqueued it the caller this transaction's unit
        -- of work runs as, and a scope that caller may run in (any, for a platform operation, as it may act anywhere). An
        -- envelope Postgres can read is held to it too; a sealed one, by the worker, which refuses one that names another.
        create or replace function public.levee_oxbow_enqueues(kind text, args jsonb, metadata jsonb) returns boolean
          language sql stable set search_path = pg_catalog, public as $$
          select by ->> 'subject' = current_setting('{SubjectSetting}', true)
            and by -> 'system' = to_jsonb(coalesce(current_setting('{SystemSetting}', true), '') = 'on')
            and case when kind in ('levee_process', 'levee_process_sealed')
              then {schema}.levee_platform()
                or (coalesce(by ->> 'scope', '') = {schema}.levee_scope() and by -> 'unscoped' = to_jsonb({schema}.levee_scope() = ''))
              else {schema}.levee_platform() or by ->> 'scope' is null
                or by ->> 'scope' in ({schema}.levee_scope(), current_setting('{CallerScopeSetting}', true))
              end
            and case kind
              when 'levee_operation' then args -> 'subject' = by -> 'subject' and args -> 'system' = by -> 'system'
                and coalesce(args -> 'scope', 'null') = coalesce(by -> 'scope', 'null')
              when 'levee_process' then args -> 'subject' = by -> 'subject' and args -> 'system' = by -> 'system'
                and coalesce(args -> 'scope', 'null') = coalesce(by -> 'scope', 'null') and args -> 'unscoped' = by -> 'unscoped'
              else kind in ('levee_operation_sealed', 'levee_process_sealed')
              end
          from (select metadata -> '{EnqueuedBy}' as by) enqueued
          where by is not null
          $$;
        revoke all on function public.levee_oxbow_enqueues(text, jsonb, jsonb) from public;

        grant usage on schema public to {app};
        grant select on public.oxbow_job to {app};
        -- The columns Oxbow's insert names, no others: an id, an attempt, an outcome are the queue's own.
        grant insert ({string.Join(", ", InsertColumns)}) on public.oxbow_job to {app};
        -- Oxbow's ON CONFLICT names the duplicate by updating it to itself; only one this transaction inserted is reached.
        grant update (kind) on public.oxbow_job to {app};
        grant usage on sequence public.oxbow_job_id_seq to {app};
        -- Oxbow reads its schema's version as it starts, in a process that only enqueues too.
        grant select on public.oxbow_migration to {app};
        grant execute on function public.oxbow_job_state_in_bitmask(bit(8), public.oxbow_job_state) to {app};
        grant execute on function public.levee_oxbow_enqueues(text, jsonb, jsonb) to {app};
        grant execute on function public.levee_oxbow_hold_attempt(bigint, timestamptz) to {app};
        drop policy if exists levee_oxbow_enqueue on public.oxbow_job;
        -- A job enters the queue as one waiting to run, in no batch, sequence or partition: what Oxbow shares across tenants
        -- is its own to set.
        create policy levee_oxbow_enqueue on public.oxbow_job for insert to {app}
          with check (levee_enqueued_in = pg_current_xact_id() and state in ('available', 'scheduled') and batch_id is null
            and sequence_key is null and sequence_continue_on is null and partition_key is null
            and public.levee_oxbow_enqueues(kind, args, metadata));
        drop policy if exists levee_oxbow_enqueued on public.oxbow_job;
        create policy levee_oxbow_enqueued on public.oxbow_job for select to {app} using (levee_enqueued_in = pg_current_xact_id());
        drop policy if exists levee_oxbow_enqueued_again on public.oxbow_job;
        create policy levee_oxbow_enqueued_again on public.oxbow_job for update to {app} using (levee_enqueued_in = pg_current_xact_id())
          with check (levee_enqueued_in = pg_current_xact_id() and public.levee_oxbow_enqueues(kind, args, metadata));
        {OxbowSchema.GetGrants(jobs)}
        -- Only the owner migrates, whatever a release of Oxbow grants on its migration table.
        revoke insert, update, delete on public.oxbow_migration from {jobs};
        drop policy if exists levee_oxbow_worker on public.oxbow_job;
        create policy levee_oxbow_worker on public.oxbow_job to {jobs} using (true) with check (true);
        """;
}
