using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;

namespace Levee.EntityFrameworkCore;

public static partial class LeveeSchema
{
    /// <summary>What a database refusal of an aggregate's write is: a version moved since the caller read it.</summary>
    internal const string AggregateStaleState = "LVA01";

    /// <summary>What a database refusal of an aggregate's write is: a write past the one aggregate an operation is held to.</summary>
    internal const string AggregateBeyondState = "LVA02";

    internal const string RootTrigger = "levee_aggregate_root";

    internal static readonly string[] PartTriggers = ["levee_aggregate_part_insert", "levee_aggregate_part_update", "levee_aggregate_part_delete"];

    /// <summary>
    /// The functions an aggregate's triggers run (0.9.0). A root's: in a versioned operation, whose unit of work names the one
    /// aggregate it's held to (<c>levee.aggregate</c>) and the version its caller saw (<c>levee.expected</c>), a write of any other
    /// root, a root inserted, or the named root's key changed, is refused; and its first write is compared with the version
    /// before it takes the row, after which the row is this transaction's to the commit. A child's, after each statement: a row
    /// moved to another root is refused, and each root its rows sit under is written, so a write of a child however it's made
    /// (raw SQL included) moves its root's version, and a trigger that drops that write is refused. Roots the unit of work's
    /// own save has locked (<c>levee.saving</c>) are left to it, since it writes each once. Outside a versioned operation the
    /// root's holds nothing. The settings are a guard against a mistake, not a boundary: SQL of the app's can set them.
    /// </summary>
    private static string AggregateFunctions(string schema) => $$"""
        create or replace function {{schema}}.levee_aggregate_key(p_row jsonb, p_columns text[]) returns text language sql immutable
          as $$ select string_agg(p_row ->> c, chr(31) order by o) from unnest(p_columns) with ordinality u(c, o) $$;
        create or replace function {{schema}}.levee_aggregate_root_written() returns trigger language plpgsql set search_path = {{schema}}, pg_temp
          as $$
          declare v_named text := nullif(current_setting('levee.aggregate', true), '');
          declare v_old text;
          declare v_new text;
          declare v_version text;
          declare v_where text;
          begin
            if v_named is null then
              return case when tg_op = 'DELETE' then old else new end;
            end if;
            if tg_op = 'INSERT' then
              raise exception 'A versioned operation inserted a row of %, a new aggregate its caller''s version doesn''t cover.', tg_table_name
                using errcode = '{{AggregateBeyondState}}',
                  hint = 'Fix: an IVersionedOperation changes the one root it names; one that creates is an operation of its own.';
            end if;
            v_old := tg_relid::oid::text || '/' || {{schema}}.levee_aggregate_key(to_jsonb(old), tg_argv);
            v_new := case when tg_op = 'UPDATE' then tg_relid::oid::text || '/' || {{schema}}.levee_aggregate_key(to_jsonb(new), tg_argv) else v_old end;
            if v_old <> v_named or v_new <> v_named then
              raise exception 'A versioned operation wrote a row of % besides the one aggregate its caller''s version covers.', tg_table_name
                using errcode = '{{AggregateBeyondState}}',
                  hint = 'Fix: an IVersionedOperation changes the one root it names; what follows in another aggregate is an operation of its own, enqueued as a job in this one.';
            end if;
            if coalesce(current_setting('levee.aggregate_held', true), '') <> 'on' then
              select string_agg(format('t.%1$I = ($1).%1$I', c), ' and ') into v_where from unnest(tg_argv) c;
              execute format('select t.xmin::text from %s t where %s', tg_relid::regclass, v_where) into v_version using old;
              if v_version is distinct from current_setting('levee.expected', true) then
                raise exception '% changed since the operation''s caller read it.', tg_table_name using errcode = '{{AggregateStaleState}}';
              end if;
              perform set_config('levee.aggregate_held', 'on', true);
            end if;
            return case when tg_op = 'DELETE' then old else new end;
          end $$;
        create or replace function {{schema}}.levee_aggregate_part_written() returns trigger language plpgsql set search_path = {{schema}}, pg_temp
          as $$
          declare v_root regclass := tg_argv[0]::regclass;
          declare v_root_key text := tg_argv[1];
          declare v_parent text := tg_argv[2];
          declare v_own text := tg_argv[3];
          declare v_touch text := tg_argv[4];
          declare v_saving text := coalesce(current_setting('levee.saving', true), '');
          declare v_moved boolean;
          declare v_keys text[];
          declare v_type text;
          declare v_there bigint;
          declare v_touched bigint;
          begin
            if tg_op = 'UPDATE' then
              -- A row's key changed too reads as one row gone and another come: a child's key is kept as written.
              execute format('select exists (select 1 from old_rows o left join new_rows n on o.%1$I = n.%1$I where n.%1$I is null or o.%2$I is distinct from n.%2$I)',
                v_own, v_parent) into v_moved;
              if v_moved then
                raise exception 'A row of % was moved from one % to another, or given another key, which no one root''s version covers.', tg_table_name, v_root
                  using errcode = '{{AggregateBeyondState}}',
                    hint = 'Fix: remove it from the root it''s in (which deletes it) and add a new one to the other, each through the root''s own method.';
              end if;
            end if;
            execute format('select array_agg(distinct r.k) from (%s) r(k) where r.k is not null',
              case tg_op when 'INSERT' then format('select %I::text from new_rows', v_parent)
                         when 'DELETE' then format('select %I::text from old_rows', v_parent)
                         else format('select %1$I::text from new_rows union all select %1$I::text from old_rows', v_parent) end)
              into v_keys;
            select array_agg(k) into v_keys from unnest(v_keys) k where position(',' || v_root::oid::text || '/' || k || ',' in v_saving) = 0;
            if v_keys is null then
              return null;
            end if;
            select format_type(a.atttypid, a.atttypmod) into v_type from pg_catalog.pg_attribute a where a.attrelid = v_root and a.attname = v_root_key;
            execute format('select count(*) from %s where %I = any($1::%s[])', v_root, v_root_key, v_type) into v_there using v_keys;
            execute format('with t as (update %s set %I = %I where %I = any($1::%s[]) returning 1) select count(*) from t', v_root, v_touch, v_touch, v_root_key, v_type)
              into v_touched using v_keys;
            if v_touched < v_there then
              raise exception 'A row of % changed, but the write of its root in % was dropped, so the aggregate''s version didn''t move.', tg_table_name, v_root
                using errcode = '{{AggregateBeyondState}}',
                  hint = 'Fix: drop the trigger that drops the root''s write, or have it pass on an update of ' || v_touch || '.';
            end if;
            return null;
          end $$;
        """;

    /// <summary>
    /// Holds every aggregate <paramref name="model"/> maps (0.9.0): its root's table and each of its child tables get Levee's
    /// triggers, so a write past the unit of work (raw SQL, a set-based update) is held as the unit of work's own are; and every
    /// table mapping an <see cref="OAuthGrant"/> (0.12.0) retires the grant a row no longer names, however it was removed or replaced. Safe to
    /// run again, and run by the owner in a migration after the tables: a table, or a column, the database doesn't have yet is
    /// left for the migration that makes it, which calls it again. The Host refuses to start while a mapped aggregate isn't held.
    /// </summary>
    public static string HoldAggregates(IModel model, string schema = "public")
    {
        ArgumentNullException.ThrowIfNull(model);
        Identifier(schema, nameof(schema));
        var sql = new System.Text.StringBuilder(AggregateFunctions(schema)).AppendLine();
        foreach (var hold in Holds(model))
        {
            sql.AppendLine(hold.Sql(schema));
        }
        return sql.ToString();
    }

    /// <summary>Each root's trigger and each child's, as the model maps them, in one order.</summary>
    internal static IEnumerable<AggregateHold> Holds(IModel model)
    {
        var language = AggregateLanguage.Of(model);
        if (language.Refusal is { } refused)
        {
            throw new InvalidOperationException(refused);
        }
        foreach (var root in model.GetEntityTypes().Where(Aggregates.IsRoot).OrderBy(e => e.Name, StringComparer.Ordinal))
        {
            var table = Aggregates.TableOf(root);
            var keys = root.FindPrimaryKey()!.Properties.Select(p => p.GetColumnName(table)!).ToList();
            yield return new AggregateHold(AuditedAggregate.RelationOf(root), RootTrigger, keys);
            foreach (var part in language.PartsOf(root))
            {
                var own = Aggregates.TableOf(part.Type);
                List<string> arguments = [AuditedAggregate.RelationOf(root), keys[0], part.Parent.Properties[0].GetColumnName(own)!,
                    part.Key.GetColumnName(own)!, language.TouchOf(root)];
                foreach (var trigger in PartTriggers)
                {
                    yield return new AggregateHold(AuditedAggregate.RelationOf(part.Type), trigger, arguments);
                }
            }
        }
        // Every table a grant is mapped on, a root's or not: wherever the model lets a row name one, its removal retires it.
        foreach (var type in model.GetEntityTypes().Where(e => SealedColumns.GrantsOf(e) is [_] && e.GetTableName() is not null).OrderBy(e => e.Name, StringComparer.Ordinal))
        {
            var table = Aggregates.TableOf(type);
            yield return new AggregateHold(AuditedAggregate.RelationOf(type), GrantRetireTrigger,
                [type.FindPrimaryKey()!.Properties[0].GetColumnName(table)!, SealedColumns.GrantsOf(type)[0].GetColumnName(table)!]);
        }
    }
}

/// <summary>One trigger an aggregate is held by: the table it's on, its name, and the arguments its function reads.</summary>
internal sealed record AggregateHold(string Relation, string Trigger, IReadOnlyList<string> Arguments)
{
    /// <summary>The columns its arguments name on its own table (the root's key, a row's key and grant, or the child's key to it and its own key).</summary>
    private IEnumerable<string> OwnColumns => Trigger is LeveeSchema.RootTrigger or LeveeSchema.GrantRetireTrigger ? Arguments : [Arguments[2], Arguments[3]];

    private static string Literal(string text) => $"'{text.Replace("'", "''", StringComparison.Ordinal)}'";

    /// <summary>
    /// What the trigger is, as it's made and as <c>pg_trigger</c> reads back: its function, its timing and events, its
    /// <c>tgtype</c> bits (row 1, before 2, insert 4, delete 8, update 16), and its transition tables.
    /// </summary>
    public (string Function, string Timing, int Type, string? Old, string? New) Kind => Trigger switch
    {
        LeveeSchema.RootTrigger => ("levee_aggregate_root_written", "before insert or update or delete", 31, null, null),
        // Every update, not only one naming the grant's column: a before trigger may change the grant on an update of another.
        LeveeSchema.GrantRetireTrigger => (LeveeSchema.GrantRetireTrigger, "after update or delete", 25, null, null),
        "levee_aggregate_part_insert" => ("levee_aggregate_part_written", "after insert", 4, null, "new_rows"),
        "levee_aggregate_part_update" => ("levee_aggregate_part_written", "after update", 16, "old_rows", "new_rows"),
        "levee_aggregate_part_delete" => ("levee_aggregate_part_written", "after delete", 8, "old_rows", null),
        _ => throw new InvalidOperationException($"{Trigger} is no trigger of Levee's."),
    };

    public string Sql(string schema)
    {
        var (function, timing, _, old, @new) = Kind;
        var referencing = (old, @new) switch
        {
            (null, null) => "for each row",
            _ => $"referencing{(old is null ? "" : $" old table as {old}")}{(@new is null ? "" : $" new table as {@new}")} for each statement",
        };
        var arguments = string.Join(", ", Arguments.Select(Literal));
        var columns = string.Join(", ", OwnColumns.Select(Literal));
        // A child's trigger names its root's key and touch column too: a replayed migration whose model renamed one since holds nothing yet.
        var root = Trigger is LeveeSchema.RootTrigger or LeveeSchema.GrantRetireTrigger ? "true"
            : $"(select count(*) from pg_catalog.pg_attribute a where a.attrelid = to_regclass({Literal(Arguments[0])}) and not a.attisdropped "
                + $"and a.attname in ({Literal(Arguments[1])}, {Literal(Arguments[4])})) = {(Arguments[1] == Arguments[4] ? 1 : 2)}";
        return $$"""
            do $levee$
            begin
              if to_regclass({{Literal(Relation)}}) is not null and {{root}}
                 and (select count(*) from pg_catalog.pg_attribute a where a.attrelid = to_regclass({{Literal(Relation)}}) and not a.attisdropped
                      and a.attname = any (array[{{columns}}])) = cardinality(array[{{columns}}]) then
                execute format('drop trigger if exists {{Trigger}} on %s', to_regclass({{Literal(Relation)}}));
                execute format('create trigger {{Trigger}} {{timing}} on %s {{referencing}} execute function {{schema}}.{{function}}(%s)',
                  to_regclass({{Literal(Relation)}}), {{Literal(arguments)}});
              end if;
            end $levee$;
            """;
    }
}
