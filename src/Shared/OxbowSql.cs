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

    /// <summary>
    /// The call that enqueued a job, in its metadata, kept only under <c>dotnet levee dev</c>: what each attempt's trace is linked
    /// to. A correlation, never trusted for anything else; no policy or key reads it.
    /// </summary>
    public const string Call = "levee:call";

    /// <summary>
    /// The scope a job was authorized in, in its metadata: a scope's key, <c>""</c> for no one's, null for the platform's.
    /// What a cancel is held to; who enqueued it is <see cref="EnqueuedBy"/>'s, which needn't be the same scope.
    /// </summary>
    public const string Target = "levee:target";

    /// <summary>
    /// The holder a job was authorized holding inside <see cref="Target"/> (0.17.0), in its metadata: a holder's key, or null for
    /// none. A row queued before it was kept names none at all, and its run isn't compared by holder.
    /// </summary>
    public const string TargetHolder = "levee:holder";

    /// <summary>Beside <see cref="TargetHolder"/>, <c>"any"</c> where the job was authorized reaching every holder's rows (Holders.Any).</summary>
    public const string TargetHolders = "levee:holders";

    /// <summary>
    /// The operation or process a job runs, by its catalog name, in its metadata (0.18.0): what staff are shown of a sealed job,
    /// whose envelope Postgres can't read. Never trusted for anything else.
    /// </summary>
    public const string JobName = "levee:operation";

    /// <summary>The attempts a job's discard is decided after (0.18.0), in its metadata: where a retry by staff would only be discarded.</summary>
    public const string EndingAttempts = "levee:attempts";

    /// <summary>
    /// What marks a transaction as running one of Levee's staff operations over the runtime, set by its port alone around its
    /// call (LEVEE004 refuses it to an app's SQL): the admin functions refuse any other.
    /// </summary>
    public const string AdminSetting = "levee.admin";

    public const string AdminMark = "levee";

    /// <summary>What Oxbow's own cancel leaves on a job's row: its completer turns a run that didn't finish into a cancelled one.</summary>
    public const string CancelRequested = "cancel_attempted_at";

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
    public const string CallerHolderSetting = "levee.caller_holder";

    /// <summary>
    /// The parent the unit of work's caller acts under by a member's consent there (0.33.0), blank for any other: a job of
    /// <see cref="ParentKind"/> is enqueued only naming it, and no other kind while it's set.
    /// </summary>
    public const string CallerParentSetting = "levee.caller_parent";

    /// <summary>The kind of an operation's job a client a member consented to at a parent enqueues: one no worker before 0.33.0 runs.</summary>
    public const string ParentKind = "levee_operation_parent";

    /// <summary>
    /// Oxbow's tables, then <see cref="Guard"/>: what <c>dotnet levee db schema --jobs</c> installs. Safe to run again: each of
    /// Oxbow's migrations runs only where the version Oxbow records is below it, so tables at this release's version are
    /// left as they are and older ones are migrated up to it.
    /// </summary>
    public static string Sql => Migrations() + "\n" + Guard();

    private static string Migrations()
    {
        var steps = OxbowSchema.GetMigrations(0).Select(m => m.Sql.Contains("$oxbow$", StringComparison.Ordinal) || m.Sql.Contains("$levee$", StringComparison.Ordinal)
            ? throw new InvalidOperationException($"Oxbow's schema version {m.Version} holds a dollar quote Levee wraps it in.")
            : $"""
                if installed < {m.Version} then
                  -- Oxbow schema version {m.Version}
                  execute $oxbow${m.Sql}$oxbow$;
                end if;
              """);
        // Read dynamically: a plpgsql expression naming the table is planned whole, so a missing one would fail it.
        return $"""
            do $levee$
            declare installed int := 0;
            begin
              if to_regclass('public.oxbow_migration') is not null then
                execute 'select coalesce(max(version), 0) from public.oxbow_migration' into installed;
              elsif to_regclass('public.oxbow_job') is not null then
                raise exception using message = {Quoted(Unrecorded, "oxbow_")};
              end if;
            {string.Join("\n", steps)}
            end $levee$;
            """;
    }

    /// <summary>
    /// What holds the app's role to enqueuing, on Oxbow's installed tables, as the owner: after Oxbow's migrations, wherever
    /// they run (<c>dotnet levee db schema --jobs</c>, the app's own migrations). Safe to run again, so an install from before
    /// it is brought up to date by running it alone (<c>dotnet levee db jobs-guard</c>). Row-level security on the queue is
    /// never forced: its owner, and the functions it owns, see every job.
    /// </summary>
    public static string Guard(string prefix = "oxbow_") => Prefixed(prefix, $"""
        -- Levee: the app's role enqueues, and sees only what its own transaction enqueued
        alter table public.{prefix}job add column if not exists levee_enqueued_in xid8;
        alter table public.{prefix}job alter column levee_enqueued_in set default pg_current_xact_id();
        alter table public.{prefix}job enable row level security;
        alter table public.{prefix}job no force row level security;

        -- Who enqueued a job, as [subject, system, scope, unscoped]: what its stamp says, or, for one of Levee's envelopes queued
        -- before stamps, what the envelope Postgres can read says, under whatever naming its serializer used. A field written
        -- twice under two namings names no one, and neither does a sealed envelope queued before stamps.
        create or replace function public.levee_oxbow_field(args jsonb, name text) returns jsonb
          language sql immutable set search_path = pg_catalog as $$
          select case when jsonb_typeof(args) = 'object'
            then (select case when count(*) = 1 then (array_agg(value))[1] end from jsonb_each(args) where lower(key) = name) end
          $$;
        create or replace function public.levee_oxbow_caller(kind text, args jsonb, metadata jsonb) returns jsonb
          language sql immutable set search_path = pg_catalog, public as $$
          select case
            when metadata ? '{EnqueuedBy}' then jsonb_build_array(metadata -> '{EnqueuedBy}' -> 'subject', metadata -> '{EnqueuedBy}' -> 'system',
              coalesce(metadata -> '{EnqueuedBy}' -> 'scope', 'null'), coalesce(metadata -> '{EnqueuedBy}' -> 'unscoped', 'false'))
            when kind in ('levee_operation', 'levee_process') and jsonb_typeof(args) = 'object' then jsonb_build_array(
              public.levee_oxbow_field(args, 'subject'), public.levee_oxbow_field(args, 'system'),
              coalesce(public.levee_oxbow_field(args, 'scope'), 'null'), coalesce(public.levee_oxbow_field(args, 'unscoped'), 'false'))
          end
          $$;
        revoke all on function public.levee_oxbow_caller(text, jsonb, jsonb) from public;

        -- Earlier shapes of what follows, so a guard run again leaves none behind.
        drop function if exists public.levee_{prefix}live_job(bytea);
        drop function if exists public.levee_{prefix}live_job(bytea, bytea);

        -- The live job of the same caller a unique insert meets: by its key, or, queued before Levee partitioned keys, by the
        -- key Oxbow computed, once the job is known to be that caller's. The lock makes a concurrent insert of the same key
        -- wait, then find the first once it commits.
        create or replace function public.levee_{prefix}live_job(key bytea, computed bytea, caller jsonb) returns bigint
          language plpgsql security definer set search_path = pg_catalog, public as $$
          begin
            perform pg_advisory_xact_lock(1818588773, hashtext(encode(key, 'hex')));
            return (select id from public.{prefix}job
                    where (unique_key = key or (unique_key = computed and public.levee_oxbow_caller(kind, args, metadata) = caller))
                      and unique_states is not null and public.{prefix}job_state_in_bitmask(unique_states, state)
                    order by unique_key = key desc
                    limit 1);
          end $$;
        revoke all on function public.levee_{prefix}live_job(bytea, bytea, jsonb) from public;

        -- As the owner, on every insert. A unique key is partitioned by who enqueued it, so one caller's key never meets
        -- another's job. Only an enqueue the insert policy admits whole (the caller the unit of work set, a job waiting to run
        -- in nothing shared) is looked up: a live duplicate of that caller's its own transaction didn't insert is skipped, its
        -- id left for Levee's insert middleware. Anything else goes on to Oxbow's ON CONFLICT and the policy, which refuses it
        -- before the conflict arbiter runs.
        create or replace function public.levee_{prefix}enqueue() returns trigger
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
              NEW.unique_key := sha256(NEW.unique_key || convert_to(public.levee_oxbow_caller(NEW.kind, NEW.args, NEW.metadata)::text, 'UTF8'));
            end if;
            if NEW.unique_key is null or NEW.unique_states is null
               or not coalesce(public.levee_{prefix}admits(NEW.levee_enqueued_in, NEW.state::text, NEW.batch_id, NEW.sequence_key,
                 NEW.sequence_continue_on, NEW.partition_key, NEW.kind, NEW.args, NEW.metadata), false) then
              return NEW;
            end if;
            live := public.levee_{prefix}live_job(NEW.unique_key, computed, public.levee_oxbow_caller(NEW.kind, NEW.args, NEW.metadata));
            if live is null
               or exists (select 1 from public.{prefix}job where id = live and unique_key = NEW.unique_key and levee_enqueued_in = pg_current_xact_id()) then
              return NEW;
            end if;
            if mark is null then
              raise exception 'A live job with this unique key exists, and this role can''t see it to return it'
                using errcode = 'unique_violation', hint = 'Enqueue through Levee''s IJobs, which names the duplicate.';
            end if;
            perform set_config('{Skipped}', coalesce(current_setting('{Skipped}', true), '') || mark || '=' || live || ';', true);
            return null;
          end $$;
        revoke all on function public.levee_{prefix}enqueue() from public;
        drop trigger if exists levee_oxbow_enqueue on public.{prefix}job;
        create trigger levee_oxbow_enqueue before insert on public.{prefix}job for each row execute function public.levee_{prefix}enqueue();

        -- A process's write, or an operation's job's unit, held to its attempt in its own transaction: the share lock lasts as
        -- that transaction does, and the rescuer and the completer wait on it. Only for the job's own caller, where it may act:
        -- any other call, or an attempt no longer running, raises {Superseded} alike, and locks nothing.
        create or replace function public.levee_{prefix}hold_attempt(job bigint, attempted timestamptz) returns void
          language plpgsql security definer set search_path = pg_catalog, public as $$
          declare
            held boolean;
          begin
            select coalesce(public.levee_oxbow_runs_as(j.kind, public.levee_oxbow_caller(j.kind, j.args, j.metadata), holding => true), false)
              into held from public.{prefix}job j where j.id = job and j.state = 'running' and j.attempted_at = attempted;
            if coalesce(held, false) then
              perform 1 from public.{prefix}job where id = job and state = 'running' and attempted_at = attempted for share;
              held := found;
            end if;
            if not coalesce(held, false) then
              raise exception 'Job %''s attempt from % is no longer the one running', job, attempted using errcode = '{Superseded}';
            end if;
          end $$;
        revoke all on function public.levee_{prefix}hold_attempt(bigint, timestamptz) from public;
        """);

    /// <summary>
    /// The version of Oxbow's schema whose functions Levee's SQL calls to insert, cancel and retry a job (<c>job_insert</c>,
    /// <c>job_cancel</c>, <c>job_retry</c>): what the grants, the inbound module's install and a Host's start refuse to go without.
    /// </summary>
    public const int Version = 4;

    /// <summary>Oxbow's functions at <paramref name="prefix"/> that Levee's SQL calls, by their full signatures.</summary>
    public static string[] Functions(string prefix) =>
    [
        $"public.{prefix}job_insert(text, jsonb, integer, text, integer, timestamptz, text[], jsonb, text)",
        $"public.{prefix}job_cancel(bigint)",
        $"public.{prefix}job_retry(bigint)",
    ];

    /// <summary>The functions of Levee's that call <see cref="Functions"/> at <paramref name="prefix"/> from its grants, by their full signatures.</summary>
    public static string[] Callers(string prefix) =>
        [$"public.levee_{prefix}cancel_job(bigint)", $"public.levee_{prefix}admin_retry(bigint, timestamptz)", $"public.levee_{prefix}admin_cancel(bigint, timestamptz)"];

    /// <summary>The queue there without the table its schema version is recorded in: {0} its table's prefix.</summary>
    public const string Unrecorded = "Oxbow's queue public.{0}job is there, but public.{0}migration, where Oxbow records its schema version, isn't, "
        + "so no migration can tell what it's to apply. Fix: as the owner, restore public.{0}migration with a row for each version the queue's "
        + "tables are at, then apply Oxbow's migrations past it and the grants again.";

    /// <summary>A queue below <see cref="Version"/>: {0} its table's prefix, {1} the version Oxbow recorded.</summary>
    public const string Behind = "Oxbow's queue public.{0}job is at schema version {1}, and Levee's functions call what version 4 installs "
        + "({0}job_insert, {0}job_cancel, {0}job_retry), so a job couldn't be enqueued, cancelled or retried.";

    /// <summary>
    /// How a queue below <see cref="Version"/> is brought up to it, before the grants: its default prefix by Levee's own install, which
    /// applies Oxbow's migrations past the version installed and is safe to run on any; any other by Oxbow's, from {1}.
    /// </summary>
    public const string BehindFix = "Fix: as the owner, before the grants, what dotnet levee db schema --jobs prints (LeveeJobsSchema.Create()), "
        + "which applies Oxbow's migrations past the version installed; where the app's own migrations install Oxbow's tables, in a new "
        + "migration of the app's: migrationBuilder.Sql(LeveeJobsSchema.Create()).";

    public const string BehindFixPrefixed = "Fix: as the owner, once, before the grants, the SQL of OxbowSchema.GetMigrations({1}, 4, \"public\", \"{0}\").";

    /// <summary>At <see cref="Version"/> or past it, a function missing or one a role that owns Levee's calls of it can't execute.</summary>
    public const string Unreachable = "Oxbow's queue public.{0}job records schema version {1}, but Levee's functions can't call {2}. Fix: as "
        + "the owner, grant execute on each function to the role named beside it; one dropped since is made again, in one transaction, by "
        + "its create function statement and its revoke from public, both from Oxbow's version 4 script (OxbowSchema.GetMigrations(3, 4, "
        + "\"public\", \"{0}\")), then that grant.";

    /// <summary><paramref name="template"/> filled with <paramref name="values"/>, as an SQL string literal.</summary>
    private static string Quoted(string template, params string[] values) =>
        "'" + string.Format(System.Globalization.CultureInfo.InvariantCulture, template, values).Replace("'", "''", StringComparison.Ordinal) + "'";

    /// <summary>
    /// Statements of a plpgsql block refusing, before Levee's calls of Oxbow's functions are made, a queue at the prefix
    /// <c>v_prefix</c> holds that is below <see cref="Version"/>, or whose functions a role that will own those calls (the one
    /// running this, and the owner of each of <paramref name="wrappers"/> already there) can't execute. The block declares
    /// <c>v_prefix text</c>, <c>v_installed int</c> and <c>v_unreachable text</c>.
    /// </summary>
    internal static string Refusal(params string[] wrappers)
    {
        static string Sql(string template, string unreachable = "") => Quoted(template, "%1$s", "%2$s", unreachable);
        var functions = string.Join(", ", Functions("' || v_prefix || '").Select(f => $"'{f}'"));
        var owners = "select r.rolname from pg_catalog.pg_proc p join pg_catalog.pg_roles r on r.oid = p.proowner "
            + $"where p.oid = any (array[{string.Join(", ", wrappers.Select(w => $"to_regprocedure('{w}')"))}]::oid[])";
        return $"""
            v_installed := 0;
            if to_regclass('public.' || v_prefix || 'migration') is null and to_regclass('public.' || v_prefix || 'job') is not null then
              raise exception using message = format({Sql(Unrecorded)}, v_prefix);
            end if;
            if to_regclass('public.' || v_prefix || 'migration') is not null then
              execute format('select coalesce(max(version), 0) from public.%I', v_prefix || 'migration') into v_installed;
            end if;
            if v_installed < {Version} then
              raise exception using message = format({Sql(Behind)}, v_prefix, v_installed),
                hint = case when v_prefix = 'oxbow_' then {Sql(BehindFix)} else format({Sql(BehindFixPrefixed)}, v_prefix, v_installed) end;
            end if;
            select string_agg(f.name || ' (' || o.rolname || ')', ', ' order by f.name, o.rolname) into v_unreachable
              from unnest(array[{functions}]) f(name)
              cross join (select current_user::name as rolname union {owners}) o
              where to_regprocedure(f.name) is null or not has_function_privilege(o.rolname, to_regprocedure(f.name), 'execute');
            if v_unreachable is not null then
              raise exception using message = format({Sql(Unreachable, "%3$s")}, v_prefix, v_installed, v_unreachable);
            end if;
            """;
    }

    /// <summary>The columns of <c>oxbow_job</c> Oxbow's insert names: the app's role inserts these, and no others.</summary>
    public static readonly string[] InsertColumns = ["args", "kind", "max_attempts", "metadata", "priority", "queue", "scheduled_at", "state",
        "tags", "unique_key", "unique_states", "batch_id", "sequence_key", "sequence_continue_on", "partition_key"];

    /// <summary>
    /// The app's role's grants on Oxbow's queue, run after Levee's (which reset the role to its allow-list): enqueue, and see
    /// only what its own transaction enqueued. Then the jobs role's: Oxbow's own, which work the queue. One statement with
    /// Levee's, so they hold together or not at all.
    /// </summary>
    /// <remarks><paramref name="schema"/> is where Levee's functions are, which the insert policy reads.</remarks>
    public static string Grants(string app, string jobs, string schema = "public", string prefix = "oxbow_") => Prefixed(prefix, $"""
        -- Levee's calls of Oxbow's functions, refused before any is made where the queue can't answer them.
        do $levee_oxbow$
        declare
          v_prefix text := '{prefix}';
          v_installed int;
          v_unreachable text;
        begin
        {Refusal(Callers(prefix))}
        end $levee_oxbow$;
        -- Whether the caller this transaction's unit of work runs as is the one a job names, where it may act: a job enqueued
        -- in a scope that caller may run in (any, for a platform operation); a process's write in its own scope, whatever the
        -- writing transaction's own flag (any scope only for a process the platform started).
        create or replace function public.levee_oxbow_runs_as(kind text, caller jsonb, holding boolean) returns boolean
          language sql stable set search_path = pg_catalog, public as $$
          select caller ->> 0 = current_setting('{SubjectSetting}', true)
            and caller -> 1 = to_jsonb(coalesce(current_setting('{SystemSetting}', true), '') = 'on')
            and case
              when holding and kind in ('levee_process', 'levee_process_sealed') then
                (caller -> 2 = 'null' and caller -> 3 = 'false')
                  or (coalesce(caller ->> 2, '') = {schema}.levee_scope() and caller -> 3 = to_jsonb({schema}.levee_scope() = ''))
              -- An operation's job holds its attempt as its run's own unit of work, where its caller may act, as it enqueued it.
              when holding then kind in ('levee_operation', 'levee_operation_sealed', '{ParentKind}')
                and ({schema}.levee_platform() or caller -> 2 = 'null'
                  or caller ->> 2 in ({schema}.levee_scope(), current_setting('{CallerScopeSetting}', true)))
              when kind in ('levee_process', 'levee_process_sealed') then {schema}.levee_platform()
                or (coalesce(caller ->> 2, '') = {schema}.levee_scope() and caller -> 3 = to_jsonb({schema}.levee_scope() = ''))
              else {schema}.levee_platform() or caller -> 2 = 'null'
                or caller ->> 2 in ({schema}.levee_scope(), current_setting('{CallerScopeSetting}', true))
              end
          $$;
        revoke all on function public.levee_oxbow_runs_as(text, jsonb, boolean) from public;

        -- What the app's role may enqueue, whole: a row of its own transaction's, waiting to run in no batch, sequence or
        -- partition (what Oxbow shares across tenants is its own to set), one of Levee's kinds stamped with the caller this
        -- transaction runs as. An envelope Postgres can read names the same caller; a sealed one is held to it by the worker.
        drop policy if exists levee_oxbow_enqueue on public.{prefix}job;
        drop policy if exists levee_oxbow_enqueued on public.{prefix}job;
        drop policy if exists levee_oxbow_enqueued_again on public.{prefix}job;
        drop function if exists public.levee_oxbow_enqueues(text, jsonb, jsonb);
        -- The holder a job's stamp names (0.17.0), none where it names none: a process's the one its transaction holds, as its
        -- scope is its transaction's (any for one the platform started, as any scope is); an operation's job its enqueuer's, as
        -- its caller's scope is. An envelope Postgres can read names the same.
        create or replace function public.levee_oxbow_holds(kind text, args jsonb, metadata jsonb) returns boolean
          language sql stable set search_path = pg_catalog, public as $$
          select (case
              when kind in ('levee_process', 'levee_process_sealed') then
                (coalesce(jsonb_typeof(metadata -> '{EnqueuedBy}' -> 'scope'), 'null') = 'null' and coalesce(metadata -> '{EnqueuedBy}' ->> 'unscoped', 'false') = 'false')
                or coalesce(metadata -> '{EnqueuedBy}' ->> 'holder', '') = coalesce(current_setting('levee.holder', true), '')
              else coalesce(metadata -> '{EnqueuedBy}' ->> 'holder', '') = coalesce(current_setting('{CallerHolderSetting}', true), '')
              end)
            and (kind not in ('levee_operation', 'levee_process', '{ParentKind}')
              or coalesce(public.levee_oxbow_field(args, 'holder') #>> '{"{}"}', '') = coalesce(metadata -> '{EnqueuedBy}' ->> 'holder', ''))
          $$;
        revoke all on function public.levee_oxbow_holds(text, jsonb, jsonb) from public;

        create or replace function public.levee_{prefix}admits(enqueued_in xid8, state text, batch_id bigint, sequence_key text,
          sequence_continue_on smallint, partition_key text, kind text, args jsonb, metadata jsonb) returns boolean
          language sql stable set search_path = pg_catalog, public as $$
          select enqueued_in = pg_current_xact_id() and state in ('available', 'scheduled') and batch_id is null
            and sequence_key is null and sequence_continue_on is null and partition_key is null
            and metadata ? '{EnqueuedBy}'
            and public.levee_oxbow_runs_as(kind, public.levee_oxbow_caller(kind, args, metadata), holding => false)
            and public.levee_oxbow_holds(kind, args, metadata)
            -- Under a member's consent at a parent, its own kind alone, naming that parent in its stamp and its envelope; any other
            -- transaction, never that kind.
            and coalesce(metadata -> '{EnqueuedBy}' ->> 'parent', '') = coalesce(current_setting('{CallerParentSetting}', true), '')
            and (kind = '{ParentKind}') = (coalesce(current_setting('{CallerParentSetting}', true), '') <> '')
            and case
              when kind in ('levee_operation', 'levee_process') then public.levee_oxbow_caller(kind, args, '{"{}"}') = public.levee_oxbow_caller(kind, args, metadata)
              when kind = '{ParentKind}' then jsonb_typeof(args) = 'object'
                and jsonb_build_array(public.levee_oxbow_field(args, 'subject'), public.levee_oxbow_field(args, 'system'),
                  coalesce(public.levee_oxbow_field(args, 'scope'), 'null'), coalesce(public.levee_oxbow_field(args, 'unscoped'), 'false'))
                  = public.levee_oxbow_caller(kind, args, metadata)
                and coalesce(metadata -> '{EnqueuedBy}' ->> 'parent', '') <> ''
                and public.levee_oxbow_field(args, 'parent') #>> '{"{}"}' = metadata -> '{EnqueuedBy}' ->> 'parent'
                and coalesce(public.levee_oxbow_field(args, 'client') #>> '{"{}"}', '') <> ''
                and public.levee_oxbow_field(args, 'access') is not null
              else kind in ('levee_operation_sealed', 'levee_process_sealed')
              end
          $$;
        revoke all on function public.levee_{prefix}admits(xid8, text, bigint, text, smallint, text, text, jsonb, jsonb) from public;

        grant usage on schema public to {app};
        grant select on public.{prefix}job to {app};
        -- The columns Oxbow's insert names, no others: an id, an attempt, an outcome are the queue's own.
        grant insert ({string.Join(", ", InsertColumns)}) on public.{prefix}job to {app};
        -- Oxbow's ON CONFLICT names the duplicate by updating it to itself; only one this transaction inserted is reached.
        grant update (kind) on public.{prefix}job to {app};
        grant usage on sequence public.{prefix}job_id_seq to {app};
        -- Oxbow reads its schema's version as it starts, in a process that only enqueues too.
        grant select on public.{prefix}migration to {app};
        grant execute on function public.{prefix}job_state_in_bitmask(bit(8), public.{prefix}job_state) to {app};
        grant execute on function public.levee_{prefix}admits(xid8, text, bigint, text, smallint, text, text, jsonb, jsonb),
          public.levee_oxbow_runs_as(text, jsonb, boolean), public.levee_oxbow_holds(text, jsonb, jsonb), public.levee_oxbow_caller(text, jsonb, jsonb),
          public.levee_oxbow_field(jsonb, text) to {app};
        grant execute on function public.levee_{prefix}hold_attempt(bigint, timestamptz) to {app};

        -- A job of Levee's cancelled by the write that runs, committed with it: Oxbow's own cancel, in the write's transaction, so
        -- its notification and its mark land only if that write commits. Held to the jobs of the write's scope as each was
        -- authorized (the platform's reach any), and to their holder; one of no one's or the platform's, or authorized where its row doesn't say,
        -- is the platform's to cancel. Another scope's job is looked at, never locked, and answered as none.
        create or replace function public.levee_{prefix}cancel_job(job bigint) returns text
          language plpgsql security definer set search_path = pg_catalog, public as $$
          declare
            found_job record;
            target text;
          begin
            select j.kind, j.args, j.metadata into found_job from public.{prefix}job j
              where j.id = job and j.kind in ({LeveeKinds});
            if not found then
              return null;
            end if;
            -- As recorded; for a job queued before it was, a process's scope (where it runs, as its stamp names it), or an
            -- operation's discard's, which keeps the scope it was authorized in.
            target := case
              when found_job.metadata ? '{Target}' then
                case when jsonb_typeof(found_job.metadata -> '{Target}') = 'string' then found_job.metadata ->> '{Target}' end
              when found_job.kind in ('levee_process', 'levee_process_sealed') then
                public.levee_oxbow_caller(found_job.kind, found_job.args, found_job.metadata) ->> 2
              when found_job.kind = 'levee_operation' then
                public.levee_oxbow_field(public.levee_oxbow_field(found_job.args, 'ending'), 'target') #>> '{"{}"}'
              end;
            if not coalesce({schema}.levee_platform() or (target <> '' and target = {schema}.levee_scope()), false) then
              return null;
            end if;
            -- And to the holder it was authorized holding, none for a row from before holders were kept: a sibling's job is no job to it.
            if coalesce(current_setting('levee.holders', true), '') <> 'any'
               and (coalesce(found_job.metadata ->> '{TargetHolder}', '') <> coalesce(current_setting('levee.holder', true), '')
                    or found_job.metadata ->> '{TargetHolders}' = 'any') then
              return null;
            end if;
            -- Oxbow's cancel waits, as its completer does, for a write the run has open (it holds the row) and for a fetch claiming it.
            return case public.{prefix}job_cancel(job) when 'waiting' then 'waiting' when 'running' then 'running' end;
          end $$;
        revoke all on function public.levee_{prefix}cancel_job(bigint) from public;
        grant execute on function public.levee_{prefix}cancel_job(bigint) to {app};
        {Admin(app, schema, prefix)}
        create policy levee_oxbow_enqueue on public.{prefix}job for insert to {app}
          with check (public.levee_{prefix}admits(levee_enqueued_in, state::text, batch_id, sequence_key, sequence_continue_on, partition_key,
            kind, args, metadata));
        create policy levee_oxbow_enqueued on public.{prefix}job for select to {app} using (levee_enqueued_in = pg_current_xact_id());
        create policy levee_oxbow_enqueued_again on public.{prefix}job for update to {app} using (levee_enqueued_in = pg_current_xact_id())
          with check (public.levee_{prefix}admits(levee_enqueued_in, state::text, batch_id, sequence_key, sequence_continue_on, partition_key,
            kind, args, metadata));
        {OxbowSchema.GetGrants(jobs, "public", prefix)}
        -- Only the owner migrates, whatever a release of Oxbow grants on its migration table.
        revoke insert, update, delete on public.{prefix}migration from {jobs};
        drop policy if exists levee_oxbow_worker on public.{prefix}job;
        create policy levee_oxbow_worker on public.{prefix}job to {jobs} using (true) with check (true);
        """);

    /// <summary>LeveeSchema.JobEndLock's number, which this file can't reach where it's compiled into the tool.</summary>
    private const int JobEndLock = 1818588776;

    /// <summary>Levee's own error codes as an SQL list: the only ones an attempt's error is believed to carry.</summary>
    private static string LeveeCodes => string.Join(", ", typeof(LeveeErrors).GetFields(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static)
        .Where(f => f.IsLiteral && f.FieldType == typeof(string)).Select(f => $"'{((string)f.GetRawConstantValue()!).Replace("'", "''", StringComparison.Ordinal)}'"));

    /// <summary>The kinds an operation's or a process's job of Levee's is queued as: what staff retry and cancel, and nothing else.</summary>
    internal const string LeveeKinds = "'levee_operation', 'levee_operation_sealed', '" + ParentKind + "', 'levee_process', 'levee_process_sealed'";

    /// <summary>
    /// Staff's reach into the queue, through Levee's admin operations alone: each function refuses a transaction that isn't the
    /// platform's marked by <see cref="AdminSetting"/>, answers what a person may see of a job (never its envelope, nor an
    /// error's text), and changes a job only where the execution staff saw is still the one there. A retried job keeps its row
    /// whole, so it runs as whoever enqueued it, authorized again as it runs.
    /// </summary>
    internal static string Admin(string app, string schema, string prefix) => $$"""
        create or replace function public.levee_{{prefix}}admin_guard() returns void
          language plpgsql stable set search_path = pg_catalog, public as $$
          begin
            if coalesce(current_setting('{{AdminSetting}}', true), '') <> '{{AdminMark}}' or not coalesce({{schema}}.levee_platform(), false) then
              raise exception 'Oxbow''s queue is administered by Levee''s staff operations alone' using errcode = '42501';
            end if;
          end $$;
        revoke all on function public.levee_{{prefix}}admin_guard() from public;

        -- An attempt's error as staff may see it, before anything leaves the owner's functions: the forms Oxbow and Levee write
        -- whole (its end, Levee's code and trace), anything else cut to its exception's type, never what it said.
        create or replace function public.levee_{{prefix}}admin_error(e jsonb) returns jsonb
          language plpgsql immutable strict set search_path = pg_catalog as $$
          declare
            said text := e ->> 'error';
            told text[] := regexp_match(said, '^(JobCancelException|JobRetryException|OperationUnavailableException): ([a-z0-9_.]+)( \(trace [0-9a-f]{32}\))?$');
          begin
            if jsonb_typeof(e) is distinct from 'object' then
              return null;
            end if;
            return jsonb_build_object('attempt', e -> 'attempt', 'at', e -> 'at', 'error', case
              when said in ('Stuck job rescued by Oxbow''s rescuer.', 'JobCancelledException: Job was cancelled remotely.') then said
              when starts_with(said, 'TimeoutException: Job timed out after ') then 'TimeoutException: Job timed out after '
              -- One of Levee's own ends, believed only with a code of Levee's: Oxbow's exceptions are public, and any code may say anything.
              when told is not null and told[2] = any (array[{{LeveeCodes}}]) then said
              when said ~ '^[A-Za-z_][A-Za-z0-9_.`]*: ' then substring(said from '^([A-Za-z_][A-Za-z0-9_.`]*): ') || ': '
            end);
          end $$;
        revoke all on function public.levee_{{prefix}}admin_error(jsonb) from public;

        -- What staff see of a job: who and where, never its arguments; each attempt's error read down to what Levee wrote there.
        create or replace function public.levee_{{prefix}}admin_view(j public.{{prefix}}job, p_errors boolean) returns jsonb
          language plpgsql stable set search_path = pg_catalog, public as $$
          declare
            caller jsonb := public.levee_oxbow_caller(j.kind, j.args, j.metadata);
            ended text;
          begin
            execute format('select state from %I.levee_job_end where job_table = $1 and job_id = $2', '{{schema}}')
              into ended using 'public.{{prefix}}job'::regclass, j.id;
            return jsonb_build_object('id', j.id, 'kind', j.kind, 'queue', j.queue, 'state', j.state::text, 'attempt', j.attempt,
              'max_attempts', j.max_attempts, 'created_at', j.created_at, 'scheduled_at', j.scheduled_at, 'attempted_at', j.attempted_at,
              'finalized_at', j.finalized_at,
              'name', coalesce(j.metadata ->> '{{JobName}}', case
                when j.kind = 'levee_operation' then public.levee_oxbow_field(j.args, 'operation') #>> '{}'
                when j.kind = 'levee_process' then public.levee_oxbow_field(j.args, 'process') #>> '{}' end),
              'targeted', j.metadata ? '{{Target}}', 'target', j.metadata -> '{{Target}}',
              'by_subject', caller ->> 0, 'by_system', caller -> 1,
              'cancel_requested', j.metadata ? '{{CancelRequested}}', 'ended', ended,
              'errors', case when p_errors then coalesce((select jsonb_agg(public.levee_{{prefix}}admin_error(e) order by n)
                  from unnest(j.errors) with ordinality u(e, n)), '[]')
                else coalesce(public.levee_{{prefix}}admin_error(j.errors[array_upper(j.errors, 1)]), 'null') end);
          end $$;
        revoke all on function public.levee_{{prefix}}admin_view(public.{{prefix}}job, boolean) from public;

        -- Newest first, a page at a time below p_before.
        create or replace function public.levee_{{prefix}}admin_jobs(p_states text[], p_queue text, p_target text, p_before bigint, p_take integer)
          returns setof jsonb
          language plpgsql stable security definer set search_path = pg_catalog, public as $$
          begin
            perform public.levee_{{prefix}}admin_guard();
            return query select public.levee_{{prefix}}admin_view(j, false) from public.{{prefix}}job j
              where (p_states is null or j.state::text = any (p_states)) and (p_queue is null or j.queue = p_queue)
                and (p_target is null or j.metadata ->> '{{Target}}' = p_target) and (p_before is null or j.id < p_before)
              order by j.id desc
              limit least(greatest(p_take, 0), 100);
          end $$;
        revoke all on function public.levee_{{prefix}}admin_jobs(text[], text, text, bigint, integer) from public;

        create or replace function public.levee_{{prefix}}admin_job(p_job bigint) returns jsonb
          language plpgsql stable security definer set search_path = pg_catalog, public as $$
          begin
            perform public.levee_{{prefix}}admin_guard();
            return (select public.levee_{{prefix}}admin_view(j, true) from public.{{prefix}}job j where j.id = p_job);
          end $$;
        revoke all on function public.levee_{{prefix}}admin_job(bigint) from public;

        -- Run again what didn't finish, by Oxbow's own retry, its row otherwise whole: who enqueued it, where it was
        -- authorized, its attempts and their errors. Only the execution staff saw (its attempted_at, none for a job never
        -- fetched), under the row's lock a fetch skips, then the job's end lock the abandonment's end decision waits on. Never one that ran to its end,
        -- one whose end Levee decided (a success committed before Oxbow knew, a discard) or decides (one declaring a discard Oxbow
        -- ended), nor one whose discard a run would only decide again.
        create or replace function public.levee_{{prefix}}admin_retry(p_job bigint, p_attempted timestamptz) returns text
          language plpgsql security definer set search_path = pg_catalog, public as $$
          declare
            j public.{{prefix}}job;
            ended text;
            attempts integer;
          begin
            perform public.levee_{{prefix}}admin_guard();
            select * into j from public.{{prefix}}job where id = p_job and kind in ({{LeveeKinds}}) for update;
            if not found then
              return 'not_found';
            end if;
            if j.attempted_at is distinct from p_attempted then
              return 'moved';
            end if;
            -- After the row, as an end Oxbow decided takes it alone (LeveeSchema.JobEndLock): whichever is first, the other sees it.
            perform pg_advisory_xact_lock({{JobEndLock}}, hashtext(('public.{{prefix}}job'::regclass)::oid::text || '/' || p_job));
            if j.state = 'running' then
              return 'running';
            end if;
            if j.state = 'completed' then
              return 'completed';
            end if;
            if j.state in ('available', 'scheduled', 'pending') then
              return 'waiting';
            end if;
            execute format('select state from %I.levee_job_end where job_table = $1 and job_id = $2', '{{schema}}')
              into ended using 'public.{{prefix}}job'::regclass, j.id;
            if ended is not null then
              return 'ended';
            end if;
            attempts := coalesce((j.metadata ->> '{{EndingAttempts}}')::integer,
              (public.levee_oxbow_field(public.levee_oxbow_field(j.args, 'ending'), 'attempts') #>> '{}')::integer);
            -- A job whose discard Levee decides, once Oxbow ended it: that end is its hook's to record, whenever it's told, and a run
            -- again would leave that word to end a later execution.
            -- So is a sealed one queued before 0.18.0, whose envelope can't say whether it declares one.
            if j.state in ('cancelled', 'discarded')
               and (attempts is not null or (right(j.kind, 7) = '_sealed' and not j.metadata ? '{{JobName}}')) then
              return 'ended';
            end if;
            if attempts is not null and j.attempt >= attempts then
              return 'spent';
            end if;
            -- Oxbow's retry answers 'spent' at its smallint ceiling, and 'duplicate' where another live job holds its unique key.
            return coalesce(public.{{prefix}}job_retry(p_job), 'not_found');
          end $$;
        revoke all on function public.levee_{{prefix}}admin_retry(bigint, timestamptz) from public;

        -- Levee's cancel, at any scope and holder: the execution staff saw alone, its notification and mark landing only if
        -- the staff's write commits.
        create or replace function public.levee_{{prefix}}admin_cancel(p_job bigint, p_attempted timestamptz) returns text
          language plpgsql security definer set search_path = pg_catalog, public as $$
          declare
            j public.{{prefix}}job;
          begin
            perform public.levee_{{prefix}}admin_guard();
            select * into j from public.{{prefix}}job where id = p_job and kind in ({{LeveeKinds}}) for no key update;
            if not found then
              return 'not_found';
            end if;
            if j.attempted_at is distinct from p_attempted then
              return 'moved';
            end if;
            return coalesce(public.{{prefix}}job_cancel(p_job), 'not_found');
          end $$;
        revoke all on function public.levee_{{prefix}}admin_cancel(bigint, timestamptz) from public;
        grant execute on function public.levee_{{prefix}}admin_jobs(text[], text, text, bigint, integer), public.levee_{{prefix}}admin_job(bigint),
          public.levee_{{prefix}}admin_retry(bigint, timestamptz), public.levee_{{prefix}}admin_cancel(bigint, timestamptz) to {{app}};
        """;

    /// <summary>Oxbow's tables, the guard, and the job table named for processes' keys, safe to rerun: <c>LeveeJobsSchema.Create</c>, and <c>db schema --jobs</c>.</summary>
    public static string Create(string schema)
    {
        Named(schema, nameof(schema));
        return Sql + "\n" + ProcessJobTable(schema);
    }

    /// <summary>The guard and the job table's name again, safe to rerun: <c>LeveeJobsSchema.Upgrade</c>, and <c>db jobs-guard</c>.</summary>
    public static string Upgrade(string schema)
    {
        Named(schema, nameof(schema));
        return Guard() + "\n" + ProcessJobTable(schema);
    }

    /// <summary>
    /// <see cref="Grants"/> for two roles named as Postgres writes them unquoted, never one role twice nor a name Postgres
    /// reads as a role specification (<c>public</c> is every login), and checked as the statement runs to be two login roles.
    /// </summary>
    public static string Granted(string app, string jobs, string schema)
    {
        Named(app, nameof(app));
        Named(jobs, nameof(jobs));
        Named(schema, nameof(schema));
        Role(app, nameof(app));
        Role(jobs, nameof(jobs));
        if (app == jobs)
        {
            throw new ArgumentException($"{app} can't be both: the app's role only enqueues, and the jobs role works the queue. Fix: a login of its own for the jobs role.", nameof(jobs));
        }
        return $"""
            do $levee_roles$
            begin
              if not exists (select 1 from pg_catalog.pg_roles where rolname = '{app}' and rolcanlogin) then
                raise exception 'The app''s role {app} isn''t a login role here'
                  using hint = 'Fix: create role {app} login, a role of its own that owns nothing, then run the grants again.';
              end if;
              if not exists (select 1 from pg_catalog.pg_roles where rolname = '{jobs}' and rolcanlogin) then
                raise exception 'The jobs role {jobs} isn''t a login role here'
                  using hint = 'Fix: create role {jobs} login, a role of its own apart from the app''s, then run the grants again.';
              end if;
            end $levee_roles$;
            {Grants(app, jobs, schema)}
            """;
    }

    // What Postgres reads in a role's place as something else: every login, the session's own, or a reserved role.
    internal static readonly string[] Specifications = ["public", "current_user", "session_user", "current_role", "user", "none", "all"];

    private static void Role(string name, string parameter)
    {
        if (Specifications.Contains(name, StringComparer.Ordinal) || name.StartsWith("pg_", StringComparison.Ordinal))
        {
            throw new ArgumentException($"\"{name}\" isn't a role a grant can name: Postgres reads it as {(name == "public" ? "every login" : "a role specification or a reserved role")}. "
                + "Fix: name the login role of its own the queue is granted to.", parameter);
        }
    }

    // Where Levee's schema is there: the sweep of processes' keys reads only a job table the owner named.
    private static string ProcessJobTable(string schema) => $"""
        do $levee$
        begin
          if to_regclass('{schema}.levee_process_job_table') is not null then
            insert into {schema}.levee_process_job_table (job_table) values ('"public"."oxbow_job"'::regclass) on conflict do nothing;
          end if;
        end $levee$;
        """;

    private static void Named(string name, string parameter)
    {
        ArgumentNullException.ThrowIfNull(name, parameter);
        if (!System.Text.RegularExpressions.Regex.IsMatch(name, "^[a-z_][a-z0-9_]{0,62}$"))
        {
            throw new ArgumentException($"\"{name}\" isn't a Postgres name Levee writes unquoted: lowercase letters, digits and underscores, starting with a letter or underscore.", parameter);
        }
    }

    /// <summary>The SQL for Oxbow's tables at <paramref name="prefix"/> (in <c>public</c>, as Levee holds them), its name checked first.</summary>
    private static string Prefixed(string prefix, string sql) =>
        System.Text.RegularExpressions.Regex.IsMatch(prefix, "^[a-z_][a-z0-9_]{0,40}$")
            ? sql
            : throw new ArgumentException($"\"{prefix}\" isn't a table prefix: lowercase letters, digits and underscores.", nameof(prefix));
}
