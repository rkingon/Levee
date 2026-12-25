namespace Levee.EntityFrameworkCore;

public static partial class LeveeSchema
{
    /// <summary>Each recorded meter's report (<see cref="IUsageRecords"/>), committed beside the operation that reported it.</summary>
    internal const string UsageTable = "levee_usage";

    /// <summary>The writer of a report, as the start check and the grants name it.</summary>
    internal static string UsageWriter(string schema) => $"{schema}.levee_usage_record(uuid, text, text, text, text, text, text, text, numeric)";

    /// <summary>
    /// Each recorded meter's report (0.23.0). The runtime role reads it, held to its scope as a billed send is and to its holder
    /// by the grants' <see cref="HolderReads"/>, and adds to it only through <c>levee_usage_record</c>, stamped with the
    /// transaction's time: it can neither backdate a report, change one, nor remove one. Granted by <see cref="Grants(string, string)"/>
    /// alone, after the holder's reads are in place, never here.
    /// </summary>
    private static string Usage(string schema) => $"""
            create table if not exists {schema}.{UsageTable} (
              id uuid primary key,
              at timestamptz not null,
              scope text,
              subject text not null,
              subject_kind text not null,
              operation text not null,
              entry text not null,
              meter text not null,
              unit text not null,
              quantity numeric not null check (quantity >= 0)
            );
            {HeldRecord(schema, UsageTable)}
            create index if not exists {UsageTable}_scope_at on {schema}.{UsageTable} (scope, at);
            create index if not exists {UsageTable}_at on {schema}.{UsageTable} (at, id);
            alter table {schema}.{UsageTable} enable row level security;
            alter table {schema}.{UsageTable} force row level security;
            -- Read as a billed send is: a tenant's its scope's, an unscoped operation's under '', a platform operation's under null,
            -- which only the platform reads; a read at a parent's level reads none.
            drop policy if exists levee_usage_read on {schema}.{UsageTable};
            create policy levee_usage_read on {schema}.{UsageTable} for select
              using ({Platform(schema)} or (scope = (select {schema}.levee_scope()) and not (select {schema}.levee_parent_level())));
            drop policy if exists levee_usage_insert on {schema}.{UsageTable};
            create policy levee_usage_insert on {schema}.{UsageTable} for insert
              with check (scope is not distinct from (select {schema}.levee_billed_send_scope()));
            revoke all on table {schema}.{UsageTable} from public;
            -- Held to the transaction's scope whoever owns it, as a billed send's writer is. Written again under its id (a commit
            -- whose answer was lost, tried again) it confirms the row is this report, or refuses: an id names one report.
            create or replace function {schema}.levee_usage_record(p_id uuid, p_scope text, p_subject text, p_subject_kind text, p_operation text,
              p_entry text, p_meter text, p_unit text, p_quantity numeric)
              returns uuid language plpgsql security definer set search_path = {schema}, pg_temp
              as $$
              declare v_scope text := {schema}.levee_billed_send_scope();
              declare v_id uuid;
              begin
                if p_scope is distinct from v_scope then
                  raise exception 'A usage report is recorded in its own transaction''s scope, not %', coalesce(p_scope, 'every scope''s') using errcode = '42501';
                end if;
                insert into {schema}.{UsageTable} (id, at, scope, subject, subject_kind, operation, entry, meter, unit, quantity)
                  values (p_id, now(), v_scope, p_subject, p_subject_kind, p_operation, p_entry, p_meter, p_unit, p_quantity)
                  on conflict (id) do nothing
                  returning id into v_id;
                if v_id is null then
                  select u.id into v_id from {schema}.{UsageTable} u
                    where u.id = p_id and u.scope is not distinct from v_scope and u.subject = p_subject and u.subject_kind = p_subject_kind
                      and u.operation = p_operation and u.entry = p_entry and u.meter = p_meter and u.unit = p_unit and u.quantity = p_quantity
                      and u.holder is not distinct from nullif(current_setting('levee.holder', true), '')
                      and u.every_holder = (coalesce(current_setting('levee.holders', true), '') = 'any');
                  if v_id is null then
                    raise exception 'Usage report % is recorded already, as another report', p_id using errcode = '42501';
                  end if;
                end if;
                return v_id;
              end $$;
            revoke all on function {UsageWriter(schema)} from public;
            """;
}
