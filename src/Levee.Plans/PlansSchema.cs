using Levee.EntityFrameworkCore;

namespace Levee.Plans;

/// <summary>
/// A partition's plan, its flags set by the platform, and its settings: each table read by the partition it names, in every
/// subscope, and written by a platform operation alone (<see cref="LeveeSchema.PartitionReadOnly"/>), so no tenant's write
/// changes what the platform decided for it, whatever code it runs.
/// </summary>
internal sealed class PlansSchema : ModuleSchema
{
    /// <summary>The schema's version, as the package declares it: 2 removes a partition's rows as it's ended.</summary>
    public const int Version = 2;

    public const string Plan = "levee_tenant_plan";

    public const string Flag = "levee_tenant_flag";

    public const string Settings = "levee_tenant_settings";

    public static readonly string[] Tables = [Plan, Flag, Settings];

    /// <summary>What every platform write of a partition's rows here calls first, as the runtime role.</summary>
    public static string Fence(string schema) => $"{schema}.levee_tenant_plan_fence(text)";

    public override IReadOnlyList<ModuleFunction> Functions(string schema) => [new(ModuleRole.Runtime, Fence(schema))];

    public override string Install(string schema) => $"""
        create table if not exists {schema}.{Plan} (
          partition text primary key,
          plan text not null
        );
        create table if not exists {schema}.{Flag} (
          partition text not null,
          flag text not null,
          enabled boolean not null,
          primary key (partition, flag)
        );
        create table if not exists {schema}.{Settings} (
          partition text not null,
          name text not null,
          value jsonb not null,
          primary key (partition, name)
        );
        {string.Join("\n", Tables.Select(t => Isolated($"{schema}.{t}", LeveeSchema.PartitionReadOnly($"{schema}.{t}", "partition", schema))))}
        {Ending(schema)}
        """;

    /// <summary>
    /// A partition's plan, flags and settings removed as it's ended (version 2), by core's <c>levee_partition_end</c> alone, so
    /// granted to no one: written as the platform, as only the platform writes them, the caller's settings given back after. Each
    /// platform write of them holds the partition's fence first, so none is made after.
    /// </summary>
    private static string Ending(string schema) => $$"""
        create or replace function {{schema}}.levee_partition_end_plans(p_partition text) returns void language plpgsql volatile security definer
          set search_path = {{schema}}, pg_temp
          as $$
          declare v_membered text := coalesce(current_setting('levee.membered', true), '');
          declare v_platform text := coalesce(current_setting('levee.platform', true), '');
          declare v_holders text := coalesce(current_setting('levee.holders', true), '');
          declare v_aggregate text := coalesce(current_setting('levee.aggregate', true), '');
          declare v_tree oid[];
          declare v_relation oid;
          declare v_fk record;
          declare v_referenced boolean;
          begin
            -- Every holder's rows seen, as the ending's finish sees them: a reference a holder's policy hid would be cascaded into.
            perform set_config('levee.membered', 'off', true);
            perform set_config('levee.platform', 'on', true);
            perform set_config('levee.holders', 'any', true);
            perform set_config('levee.aggregate', '', true);
            -- Each of its tables and each inheriting from one, whose rows go too, and only those: held first, so a foreign key added
            -- to one waits (row exclusive, which another partition's ending doesn't), and its rows, so a reference made after waits
            -- and then fails. A row of another table referencing one of them holds the ending, rather than be cascaded into or refuse it.
            v_tree := array(
              with recursive tree(relation) as (
                select unnest(array[{{string.Join(", ", Tables.Select(t => $"'{schema}.{t}'::regclass::oid"))}}])
                union select i.inhrelid from pg_catalog.pg_inherits i join tree t on i.inhparent = t.relation)
              select t.relation from tree t);
            foreach v_relation in array v_tree loop
              execute format('lock table only %s in row exclusive mode', v_relation::regclass);
              execute format('select 1 from only %s t where t.partition = $1 for update', v_relation::regclass) using p_partition;
            end loop;
            for v_fk in
              select k.conrelid::regclass as child, k.confrelid::regclass as parent,
                (select string_agg(format('%I', a.attname), ', ' order by u.n) from unnest(k.conkey) with ordinality u(attnum, n)
                  join pg_catalog.pg_attribute a on a.attrelid = k.conrelid and a.attnum = u.attnum) as child_columns,
                (select string_agg(format('%I', a.attname), ', ' order by u.n) from unnest(k.confkey) with ordinality u(attnum, n)
                  join pg_catalog.pg_attribute a on a.attrelid = k.confrelid and a.attnum = u.attnum) as parent_columns
              from pg_catalog.pg_constraint k
              where k.contype = 'f' and k.confrelid = any (v_tree)
            loop
              execute format('select exists (select 1 from %s where (%s) in (select %s from %s where partition = $1))',
                v_fk.child, v_fk.child_columns, v_fk.parent_columns, v_fk.parent) into v_referenced using p_partition;
              if v_referenced then
                raise exception 'has rows in % that reference its rows in Levee''s %', v_fk.child, v_fk.parent using errcode = '{{LeveeSchema.PartitionHeldState}}',
                  hint = 'Fix: remove them in the same write before EndAsync, or drop that foreign key: Levee''s plans tables are its own.';
              end if;
            end loop;
            foreach v_relation in array v_tree loop
              execute format('delete from only %s t where t.partition = $1', v_relation::regclass) using p_partition;
            end loop;
            perform set_config('levee.aggregate', v_aggregate, true);
            perform set_config('levee.holders', v_holders, true);
            perform set_config('levee.platform', v_platform, true);
            perform set_config('levee.membered', v_membered, true);
          end $$;
        revoke all on function {{schema}}.levee_partition_end_plans(text) from public;
        -- The partition p_partition held from its ending until the platform's write commits, refused where it was ended: taken
        -- before the write touches any of its rows, so none the ending would remove is held while it waits.
        create or replace function {{schema}}.levee_tenant_plan_fence(p_partition text) returns void language plpgsql volatile security definer
          set search_path = {{schema}}, pg_temp
          as $$
          begin
            {{LeveeSchema.PartitionFenced(schema, "p_partition")}}
          end $$;
        revoke all on function {{Fence(schema)}} from public;
        """;
}
