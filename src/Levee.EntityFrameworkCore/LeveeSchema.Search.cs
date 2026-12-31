using System.Globalization;
using System.Text;
using Microsoft.EntityFrameworkCore.Metadata;

namespace Levee.EntityFrameworkCore;

public static partial class LeveeSchema
{
    /// <summary>The registry of each searched table's generation: owner-only, read by Levee's search functions alone.</summary>
    internal const string SearchIndexTable = "levee_search_index";

    /// <summary>The longest text a search reads, and the most words.</summary>
    internal const int SearchTextLimit = 256;

    internal const int SearchWordLimit = 8;

    /// <summary>A table up to this many rows is filled inside the migration that installs its search; a larger one by <see cref="FillSearch"/>.</summary>
    internal const int SearchFillInPlace = 10_000;

    /// <summary>
    /// What every searched value and every search is classified, split and folded under: Unicode's own letters, digits and case
    /// by ICU's root locale, alike whatever the database's locale or the server's C library.
    /// </summary>
    internal const string SearchCollation = "pg_catalog.\"und-x-icu\"";

    /// <summary>A search's input past Levee's limits: answered <c>input.invalid</c>.</summary>
    internal const string SearchInputState = "LVS01";

    /// <summary>A search still being filled, or rebuilt: answered <c>store.unavailable</c>.</summary>
    internal const string SearchFillingState = "LVS02";

    /// <summary>
    /// Each owner step a table under search needs run after the migrations: the generations still filling, a batch at a time,
    /// each its own transaction, so the app's writes go on between them; then the words a contended or repeatable-read delete
    /// left, dropped where nothing holds them. Nothing where no table is searched. Run as one statement outside any transaction
    /// (the Tool's, after <c>MigrateAsync</c>, or the owner's on a schedule), since it commits as it goes.
    /// </summary>
    public static string FillSearch(string schema = "public")
    {
        Identifier(schema, nameof(schema));
        return $$"""
            do $levee$
            begin
              if to_regprocedure('{{schema}}.levee_search_fill()') is not null then
                call {{schema}}.levee_search_fill();
              end if;
            end $levee$;
            """;
    }

    /// <summary>
    /// What <see cref="LeveeMigrationBuilderExtensions.EnableDeclaredSearch"/> runs: Levee's search functions, made or brought up to
    /// this release, then each table <paramref name="model"/> declares searched, installed where it isn't as declared (a new
    /// generation where what it stores or its isolation changed, or its triggers aren't whole, the old one answering until the
    /// new one is ready) and filled in place up to
    /// <see cref="SearchFillInPlace"/> rows, and every generation of a table the model maps and no longer declares searched dropped.
    /// </summary>
    internal static string DeclaredSearch(IReadOnlyModel model, string schema = "public")
    {
        Identifier(schema, nameof(schema));
        var searches = Searches.Of(model).ToList();
        var sql = new StringBuilder("do $levee$ begin perform pg_catalog.set_config('levee.search_code', " + SearchCode(schema) + ", false); end $levee$;\n");
        // A model declaring none installs nothing: it only drops what an earlier declaration left.
        sql.Append(searches.Count == 0 ? "" : SearchFunctions(schema));
        foreach (var search in searches)
        {
            sql.AppendLine(SearchTable(search, schema));
        }
        sql.AppendLine(CultureInfo.InvariantCulture, $$"""
            -- A search's matching rewritten in place (another strictness, another release's code): a kept read answered by the old
            -- one would go on showing what it matched.
            do $levee$
            begin
              if pg_catalog.current_setting('levee.search_code', true) is distinct from {{SearchCode(schema)}}
                 and to_regprocedure('{{schema}}.levee_read_generation_count(text)') is not null then
                perform {{schema}}.levee_read_generation_count('');
              end if;
              perform pg_catalog.set_config('levee.search_code', '', false);
            end $levee$;
            """);
        // Last, a drop of what's no longer declared, which moves kept reads on itself where it drops anything.
        var undeclared = string.Join(", ", Searches.Unsearched(model).Select(t => $"to_regclass('{t.Replace("'", "''", StringComparison.Ordinal)}')"));
        sql.AppendLine(CultureInfo.InvariantCulture, $$"""
            do $levee$
            declare g record;
            begin
              if to_regclass('{{schema}}.{{SearchIndexTable}}') is null then return; end if;
              -- A table this model maps and no longer declares searched, or one gone, keeps none of its words. A table it doesn't map
              -- is another model's (a library's own store, a second context), whose searches its own migrations keep.
              for g in select i.id from {{schema}}.{{SearchIndexTable}} i
                       where not exists (select 1 from pg_catalog.pg_class c where c.oid = i.relation)
                          or i.relation in (select r::oid from unnest(array[{{(undeclared.Length == 0 ? "null" : undeclared)}}]::regclass[]) r where r is not null) loop
                perform {{schema}}.levee_search_drop(g.id);
              end loop;
            end $levee$;
            """);
        return sql.ToString();
    }

    /// <summary>
    /// Levee's search functions, made where they're missing and brought up to this release where they're there: the registry,
    /// the normalisers rows and queries share, the distance, the dispatcher the app's role calls and what its start asks.
    /// </summary>
    private static string SearchFunctions(string schema) => $$"""
        do $levee$
        declare v_extension text;
        begin
          if pg_catalog.getdatabaseencoding() <> 'UTF8' then
            raise exception 'Levee''s search folds accents by Unicode normalisation, which needs a UTF8 database; this one is %', pg_catalog.getdatabaseencoding()
              using hint = 'Fix: create the app''s database with encoding ''UTF8''.';
          end if;
          if to_regcollation('{{SearchCollation}}') is null then
            raise exception 'Levee''s search classifies and folds letters and digits by Unicode, under ICU''s collation {{SearchCollation}}, which this server doesn''t have'
              using hint = 'Fix: run the app''s database on a Postgres built with ICU (--with-icu), as the official images and managed hosts are.';
          end if;
          select n.nspname into v_extension from pg_catalog.pg_extension e join pg_catalog.pg_namespace n on n.oid = e.extnamespace where e.extname = 'fuzzystrmatch';
          if v_extension is null then
            begin
              execute 'create extension fuzzystrmatch schema {{schema}}';
              v_extension := '{{schema}}';
            exception when insufficient_privilege or feature_not_supported or undefined_file or undefined_object then
              raise exception 'Levee''s search needs the fuzzystrmatch extension, which % can''t create here: %', current_user, sqlerrm
                using hint = 'Fix: as a role with CREATE on the database (fuzzystrmatch is a trusted extension from Postgres 13), or as the host''s administrator: create extension fuzzystrmatch; then run the migration again.';
            end;
          end if;
          if not has_schema_privilege(v_extension, 'usage')
             or not has_function_privilege(format('%I.levenshtein_less_equal(text, text, integer)', v_extension), 'execute') then
            raise exception 'fuzzystrmatch is in schema %, whose levenshtein_less_equal % can''t run', v_extension, current_user
              using hint = format('Fix: as its owner, grant usage on schema %I and execute on function %I.levenshtein_less_equal(text, text, integer) to %I.', v_extension, v_extension, current_user);
          end if;
          -- Two Levenshtein edits per allowed one: a superset of the words within the allowance, a transposition counting two here.
          execute format($f$create or replace function {{schema}}.levee_search_near(a text, b text, k integer) returns boolean
            language sql immutable parallel safe as 'select %I.levenshtein_less_equal(a, b, 2 * k) <= 2 * k'$f$, v_extension);
        end $levee$;

        -- Each table's generations: the one answering, and the one filling to replace it. What makes its code is kept here, so an
        -- upgrade writes it again with no model.
        create table if not exists {{schema}}.{{SearchIndexTable}} (
          id integer generated always as identity primary key,
          relation oid not null,
          definition text not null,
          isolation text not null,
          state text not null check (state in ('filling', 'ready')),
          cursor text,
          passed text[] not null default '{}',
          swept boolean not null default false,
          analyzed boolean not null default false,
          key_column text not null,
          key_type text not null,
          key_declared text not null,
          key_collation text not null,
          scope_column text not null,
          typos text not null,
          numbers smallint[] not null,
          kinds text[] not null,
          columns text[] not null,
          folding text,
          types text[]
        );
        alter table {{schema}}.{{SearchIndexTable}} add column if not exists folding text;
        alter table {{schema}}.{{SearchIndexTable}} add column if not exists types text[];
        alter table {{schema}}.{{SearchIndexTable}} add column if not exists passed text[] not null default '{}';
        alter table {{schema}}.{{SearchIndexTable}} add column if not exists swept boolean not null default false;
        alter table {{schema}}.{{SearchIndexTable}} add column if not exists analyzed boolean not null default false;
        create unique index if not exists {{SearchIndexTable}}_relation on {{schema}}.{{SearchIndexTable}} (relation, state);
        revoke all on table {{schema}}.{{SearchIndexTable}} from public;

        -- What every searched value and every search is folded by, so a row's words and a query's are made alike: compatibility
        -- decomposition, combining marks dropped, lower case, always under Levee's collation, never a column's or the database's.
        -- A final sigma (962) is a sigma (963): ICU lowers a capital one by its place in the text, so a word typed so far would
        -- be no prefix of the word stored. Named by code point, since every database is sent this text, UTF8 or not.
        create or replace function {{schema}}.levee_search_fold(p text) returns text language sql immutable strict parallel safe
          as $$ select pg_catalog.translate(pg_catalog.lower(pg_catalog.regexp_replace(pg_catalog.normalize(p collate {{SearchCollation}}, 'NFKD'), E'[\\u0300-\\u036f]', '', 'g')), pg_catalog.chr(962), pg_catalog.chr(963)) $$;

        -- The version of what folds and classifies: words a generation made under another (ICU upgraded with the server) are
        -- made again beside it.
        create or replace function {{schema}}.levee_search_folding() returns text language sql stable
          as $$ select pg_catalog.pg_collation_actual_version(to_regcollation('{{SearchCollation}}')) $$;

        -- The kind of type each column is (text-like, a number), as a generation records it: one made from text holds other
        -- words than the same values as numbers would. A varchar's length, or an integer's width, changes none.
        create or replace function {{schema}}.levee_search_types(p_table regclass, p_columns text[]) returns text[] language sql stable
          as $$ select array(select coalesce((select t.typcategory::text from pg_catalog.pg_attribute a join pg_catalog.pg_type t on t.oid = a.atttypid
                                               where a.attrelid = p_table and a.attname = c.name and not a.attisdropped), '')
                             from unnest(p_columns) with ordinality c(name, o) order by c.o) $$;
        -- What a generation was made from: an earlier build's, which records none, read text alone.
        create or replace function {{schema}}.levee_search_typed(p_id integer) returns text[] language sql stable
          as $$ select coalesce(i.types, pg_catalog.array_fill('S'::text, array[pg_catalog.cardinality(i.columns)])) from {{schema}}.{{SearchIndexTable}} i where i.id = p_id $$;
        revoke all on function {{schema}}.levee_search_types(regclass, text[]), {{schema}}.levee_search_typed(integer) from public;

        -- A value's words: each whitespace-separated part with its punctuation dropped (F-150 is f150, O'Brien obrien), and
        -- each run of letters and digits punctuation split (smith and jones of smith-jones), at most 64 characters each. An
        -- array, made in a loop: a set-returning function is planned again for every row it's called on.
        create or replace function {{schema}}.levee_search_words(p text) returns text[] language plpgsql immutable strict parallel safe
          as $$
          declare v_words text[] := '{}'; v_part text; v_run text; v_word text;
          begin
            -- Every classification under Levee's collation, never the column's the value came from or the database's.
            foreach v_part in array pg_catalog.regexp_split_to_array({{schema}}.levee_search_fold(p) collate {{SearchCollation}}, E'\\s+') loop
              v_word := pg_catalog.left(pg_catalog.regexp_replace(v_part collate {{SearchCollation}}, '[^[:alnum:]]+', '', 'g'), 64);
              if v_word <> '' and not v_word = any (v_words) then
                v_words := v_words || v_word;
              end if;
              if v_part collate {{SearchCollation}} ~ '[^[:alnum:]]' then
                foreach v_run in array pg_catalog.regexp_split_to_array(v_part collate {{SearchCollation}}, '[^[:alnum:]]+') loop
                  v_word := pg_catalog.left(v_run, 64);
                  if v_word <> '' and not v_word = any (v_words) then
                    v_words := v_words || v_word;
                  end if;
                end loop;
              end if;
            end loop;
            return v_words;
          end $$;

        -- The name of an address, made words where a field asks it: the part before its last @ (a domain holds none), cut at
        -- its first + (a tag routes mail and names no one). None without an @: a name can't be told from a domain there. Its
        -- delimiters found byte for byte, whatever the column's collation.
        create or replace function {{schema}}.levee_search_email_name(p text) returns text language sql immutable strict parallel safe
          as $$ select case when pg_catalog.strpos(p collate "C", '@') > 0
                            then pg_catalog.split_part(pg_catalog.left(p, pg_catalog.char_length(p) - pg_catalog.strpos(pg_catalog.reverse(p) collate "C", '@')) collate "C", '+', 1) end $$;

        -- A search's words, in the order typed: each part with its punctuation dropped, as a row's are, so %, _ and \ are never patterns.
        create or replace function {{schema}}.levee_search_tokens(p text) returns text[] language plpgsql immutable strict parallel safe
          as $$
          declare v_tokens text[] := '{}'; v_part text; v_word text;
          begin
            foreach v_part in array pg_catalog.regexp_split_to_array({{schema}}.levee_search_fold(p) collate {{SearchCollation}}, E'\\s+') loop
              v_word := pg_catalog.left(pg_catalog.regexp_replace(v_part collate {{SearchCollation}}, '[^[:alnum:]]+', '', 'g'), 64);
              if v_word <> '' then
                v_tokens := v_tokens || v_word;
              end if;
            end loop;
            return v_tokens;
          end $$;

        -- Each of a search's words, aligned with levee_search_tokens, as the email address its part was typed as: the part
        -- whole, as an email is stored, where it holds an @ and makes that one word, else null. Each part folded and split
        -- again, as the whole text is there, so the words come in the same order.
        create or replace function {{schema}}.levee_search_token_emails(p text) returns text[] language plpgsql immutable strict parallel safe
          as $$
          declare v_emails text[] := '{}'; v_raw text; v_part text; v_word text; v_words integer;
          begin
            foreach v_raw in array pg_catalog.regexp_split_to_array(p collate {{SearchCollation}}, E'\\s+') loop
              v_words := 0;
              foreach v_part in array pg_catalog.regexp_split_to_array({{schema}}.levee_search_fold(v_raw) collate {{SearchCollation}}, E'\\s+') loop
                v_word := pg_catalog.left(pg_catalog.regexp_replace(v_part collate {{SearchCollation}}, '[^[:alnum:]]+', '', 'g'), 64);
                if v_word <> '' then
                  v_words := v_words + 1;
                end if;
              end loop;
              if v_words > 0 then
                v_emails := v_emails || pg_catalog.array_fill(case when v_words = 1 and pg_catalog.strpos(v_raw, '@') > 0
                                                                   then {{schema}}.levee_search_identifier('email', v_raw) end, array[v_words]);
              end if;
            end loop;
            return v_emails;
          end $$;

        -- An identifier as it's stored and matched, by its kind: an email trimmed and lower-cased whole (+ and . kept); a code
        -- folded, letters and digits only; a phone folded, its digits reversed, so a number's end is a prefix. A value past 256
        -- characters, or a phone past 32 digits, is its first 200 and its SHA-256, so two long ones never merge.
        create or replace function {{schema}}.levee_search_identifier(p_kind text, p text) returns text language plpgsql immutable strict parallel safe
          as $$
          declare v text := case p_kind
              when 'email' then pg_catalog.lower(pg_catalog.btrim(p collate {{SearchCollation}}))
              when 'phone' then pg_catalog.reverse(pg_catalog.regexp_replace({{schema}}.levee_search_fold(p) collate {{SearchCollation}}, '[^[:digit:]]+', '', 'g'))
              else pg_catalog.regexp_replace({{schema}}.levee_search_fold(p) collate {{SearchCollation}}, '[^[:alnum:]]+', '', 'g') end;
          begin
            if v = '' then return null; end if;
            if (p_kind = 'phone' and pg_catalog.char_length(v) > 32) or pg_catalog.char_length(v) > 256 then
              return pg_catalog.left(v, 200) || '#' || pg_catalog.encode(pg_catalog.sha256(pg_catalog.convert_to(v, 'UTF8')), 'hex');
            end if;
            return v;
          end $$;

        -- The mistakes a search's word may hold: none with a digit of any script in it; otherwise by its length and the declared strictness.
        create or replace function {{schema}}.levee_search_allowance(p text, p_typos text) returns integer language sql immutable strict parallel safe
          as $$ select case when p collate {{SearchCollation}} ~ '[[:digit:]]' or p_typos = 'none' then 0
                            when p_typos = 'fewer' then case when pg_catalog.char_length(p) <= 4 then 0 when pg_catalog.char_length(p) <= 8 then 1 else 2 end
                            else case when pg_catalog.char_length(p) <= 2 then 0 when pg_catalog.char_length(p) <= 5 then 1 else 2 end end $$;

        -- The cheapest way to cover each of p_n typed words once, read from p_packed: a word by its own match (a bit at 40 past its
        -- place; its cost in four bits at four times its place), or two neighbours by one joined word for 2 (a bit at 50 past the
        -- first's place). Null where some word can't be covered.
        create or replace function {{schema}}.levee_search_cover(p_n integer, p_packed bigint) returns integer
          language plpgsql immutable strict parallel safe
          as $$
          declare v_before integer; v_last integer := 0; v_best integer; i integer;
          begin
            for i in 1..p_n loop
              v_best := case when (p_packed >> (40 + i)) & 1 = 1 then v_last + ((p_packed >> (4 * i)) & 15)::integer end;
              if i > 1 and (p_packed >> (49 + i)) & 1 = 1 then
                v_best := least(v_best, v_before + 2);
              end if;
              v_before := v_last;
              v_last := v_best;
            end loop;
            return v_last;
          end $$;

        -- Optimal string alignment distance, bounded by k: insertions, deletions, substitutions and a transposition of two
        -- adjacent characters each count one. k + 1 for anything further.
        create or replace function {{schema}}.levee_search_distance(a text, b text, k integer) returns integer language plpgsql immutable strict parallel safe
          as $$
          declare la integer := pg_catalog.char_length(a); lb integer := pg_catalog.char_length(b);
            prev2 integer[]; prev integer[]; cur integer[]; i integer; j integer; c integer; best integer; ca text; cb text;
          begin
            if abs(la - lb) > k then return k + 1; end if;
            prev := array(select pg_catalog.generate_series(0, lb));
            prev2 := prev;
            for i in 1..la loop
              cur := array[i] || pg_catalog.array_fill(0, array[lb]);
              ca := pg_catalog.substr(a, i, 1);
              best := cur[1];
              for j in 1..lb loop
                cb := pg_catalog.substr(b, j, 1);
                c := least(prev[j + 1] + 1, cur[j] + 1, prev[j] + case when ca = cb then 0 else 1 end);
                if i > 1 and j > 1 and ca = pg_catalog.substr(b, j - 1, 1) and pg_catalog.substr(a, i - 1, 1) = cb then
                  c := least(c, prev2[j - 1] + 1);
                end if;
                cur[j + 1] := c;
                best := least(best, c);
              end loop;
              if best > k then return k + 1; end if;
              prev2 := prev;
              prev := cur;
            end loop;
            return least(prev[lb + 1], k + 1);
          end $$;

        -- What a searched table's isolation is, as its search compares it with what it was installed under: row-level security
        -- on and forced, and each policy whole (command, permissive, roles, expressions, and the functions and columns, with
        -- whether each is not null, it depends on). Read under this fixed search path, so names print alike every time.
        create or replace function {{schema}}.levee_search_isolation(p_table regclass) returns text language sql stable
          set search_path = {{schema}}, pg_catalog
          as $$ select c.relrowsecurity::text || '|' || c.relforcerowsecurity::text || '|' || coalesce((
                  select string_agg(p.polname || ';' || p.polcmd::text || ';' || p.polpermissive::text || ';' || p.polroles::text || ';'
                      || coalesce(pg_get_expr(p.polqual, p.polrelid), '') || ';' || coalesce(pg_get_expr(p.polwithcheck, p.polrelid), '') || ';'
                      || coalesce((select string_agg(case when d.refclassid = 'pg_proc'::regclass then d.refobjid::regprocedure::text
                                                          else (select a.attname || ':' || a.attnotnull::text from pg_attribute a
                                                                where a.attrelid = d.refobjid and a.attnum = d.refobjsubid) end, ',' order by 1)
                                   from pg_depend d where d.classid = 'pg_policy'::regclass and d.objid = p.oid and d.refobjsubid >= 0
                                     and (d.refclassid = 'pg_proc'::regclass or (d.refclassid = 'pg_class'::regclass and d.refobjsubid > 0))), ''),
                    '/' order by p.polname)
                  from pg_policy p where p.polrelid = c.oid), '')
                from pg_class c where c.oid = p_table $$;

        -- Every scope's rows visible to what keeps a search, until narrowed again: set in the body, not as a function's SET, which
        -- Postgres refuses a role that isn't a superuser for a setting no extension defines.
        create or replace function {{schema}}.levee_search_widen() returns text[] language plpgsql
          as $$
          declare v_was text[] := array[current_setting('levee.platform', true), current_setting('levee.membered', true)];
          begin
            perform set_config('levee.platform', 'on', true);
            perform set_config('levee.membered', '', true);
            return v_was;
          end $$;
        create or replace function {{schema}}.levee_search_narrow(p_was text[]) returns void language plpgsql
          as $$
          begin
            perform set_config('levee.platform', coalesce(p_was[1], ''), true);
            perform set_config('levee.membered', coalesce(p_was[2], ''), true);
          end $$;
        revoke all on function {{schema}}.levee_search_widen(), {{schema}}.levee_search_narrow(text[]) from public;

        -- Whether a catalog row's xmax is a change committed after this snapshot was taken: what the snapshot reads of it is then
        -- no longer what holds. An updater that rolled back, one still running, and one (or a lock) committed before the snapshot
        -- are none: the row read is still the one that holds, so it never fails a search for good.
        create or replace function {{schema}}.levee_search_replaced(p_xmax xid) returns boolean language plpgsql stable
          as $$
          declare v_snapshot pg_catalog.pg_snapshot := pg_catalog.pg_current_snapshot();
            v_next bigint := pg_catalog.pg_snapshot_xmax(pg_catalog.pg_current_snapshot())::text::bigint; v_xid bigint;
          begin
            -- The full transaction id of the 32-bit one: the one nearest the snapshot's next, within half the space of ids either
            -- way, since a row's xmax is younger than every id Postgres still compares and may have begun after the snapshot.
            v_xid := ((v_next >> 32) << 32) | p_xmax::text::bigint;
            if v_xid > v_next + 2147483648 then
              v_xid := v_xid - 4294967296;
            elsif v_xid <= v_next - 2147483648 then
              v_xid := v_xid + 4294967296;
            end if;
            if v_xid < 3 then return false; end if;
            return coalesce(pg_catalog.pg_xact_status(v_xid::text::xid8) = 'committed', false)
              and not pg_catalog.pg_visible_in_snapshot(v_xid::text::xid8, v_snapshot);
          end $$;
        revoke all on function {{schema}}.levee_search_replaced(xid) from public;

        -- The full transaction id of a row's 32-bit xmax: the one nearest the snapshot's next (or p_next), within half the space
        -- of ids either way, since a row's xmax is younger than every id Postgres still compares and may have begun after it.
        create or replace function {{schema}}.levee_search_xid8(p_xmax xid, p_next bigint default null) returns xid8 language plpgsql stable
          as $$
          declare v_next bigint := coalesce(p_next, pg_catalog.pg_snapshot_xmax(pg_catalog.pg_current_snapshot())::text::bigint); v_xid bigint;
          begin
            v_xid := ((v_next >> 32) << 32) | p_xmax::text::bigint;
            if v_xid > v_next + 2147483648 then
              v_xid := v_xid - 4294967296;
            elsif v_xid <= v_next - 2147483648 then
              v_xid := v_xid + 4294967296;
            end if;
            -- The frozen and bootstrap ids (below 3) settled long ago: no fate to ask.
            return case when v_xid < 3 then null else v_xid::text::xid8 end;
          end $$;

        -- Whether a posting whose xmax this is is live and nobody is deleting it: none set, or its deleter rolled back. Nothing
        -- locks a posting (only its row's writer deletes it), so a posting's xmax is that deleter's id, never a lock or a
        -- multixact; one too old for its fate to be known is long settled, and a committed deleter's posting is gone.
        create or replace function {{schema}}.levee_search_live(p_xmax xid) returns boolean language plpgsql stable
          as $$
          begin
            if p_xmax = '0'::xid then return true; end if;
            return coalesce(pg_catalog.pg_xact_status({{schema}}.levee_search_xid8(p_xmax)), 'aborted') = 'aborted';
          end $$;
        revoke all on function {{schema}}.levee_search_live(xid), {{schema}}.levee_search_xid8(xid, bigint) from public;

        -- Drops a generation whole: its triggers, its tables and functions, its registry row.
        create or replace function {{schema}}.levee_search_drop(p_id integer) returns void language plpgsql
          set search_path = {{schema}}, pg_temp
          as $$
          declare v_relation oid; v_name text;
          begin
            select i.relation into v_relation from {{schema}}.{{SearchIndexTable}} i where i.id = p_id;
            if v_relation is not null and exists (select 1 from pg_catalog.pg_class c where c.oid = v_relation) then
              foreach v_name in array array['insert', 'update', 'delete', 'truncate'] loop
                execute format('drop trigger if exists %I on %s', 'levee_search_' || p_id || '_' || v_name, v_relation::regclass);
              end loop;
            end if;
            for v_name in select p.oid::regprocedure::text from pg_catalog.pg_proc p
                          where p.pronamespace = '{{schema}}'::regnamespace and p.proname like 'levee\_search\_' || p_id || '\_%' loop
              execute 'drop function if exists ' || v_name;
            end loop;
            execute format('drop table if exists {{schema}}.%I, {{schema}}.%I, {{schema}}.%I, {{schema}}.%I',
              'levee_search_' || p_id || '_words', 'levee_search_' || p_id || '_terms', 'levee_search_' || p_id || '_keys', 'levee_search_' || p_id || '_loose');
            delete from {{schema}}.{{SearchIndexTable}} where id = p_id;
            -- A kept read answered from it would still show what it matched.
            if to_regprocedure('{{schema}}.levee_read_generation_count(text)') is not null then
              perform {{schema}}.levee_read_generation_count('');
            end if;
          end $$;

        -- Whether a table's key column has a unique index checked at once, whole and in use. A key used again only once the old
        -- row's deleter has finished, the index waiting for it, is what lets a write take the fate of a posting it sees as
        -- settled: a deferred key wouldn't wait. The installer refuses a table without one, and a Host's start one that lost it.
        create or replace function {{schema}}.levee_search_keyed(p_table regclass, p_key text) returns boolean language sql stable
          set search_path = {{schema}}, pg_temp
          as $keyed$ select exists (select 1 from pg_catalog.pg_index x join pg_catalog.pg_attribute a on a.attrelid = x.indrelid and a.attnum = x.indkey[0]
                                    where x.indrelid = p_table and x.indisunique and x.indimmediate and x.indisvalid and x.indisready and x.indislive
                                      and x.indnkeyatts = 1 and x.indpred is null and a.attname = p_key) $keyed$;
        revoke all on function {{schema}}.levee_search_keyed(regclass, text) from public;

        -- The search an earlier build installed, which took no strictness: left beside this one, a call would be ambiguous.
        drop function if exists {{schema}}.levee_search(regclass, text, integer);

        -- The search the app's role calls: the candidates p_text finds in p_table that the caller's own scope reaches, best first
        -- (ties by the highest key), at most p_limit (none asked: a thousand; never more than {{Searches.Ceiling}}), each saying
        -- whether more were left past the cap, forgiving the typos p_typos asks or the table declares, whichever is stricter (none
        -- asked: the declared). A table under any isolation but the one it was installed under answers nothing: it's refused.
        create or replace function {{schema}}.levee_search(p_table regclass, p_text text, p_limit integer, p_typos text default null)
          returns table(key text, rank integer, truncated boolean)
          -- Planned as few rows, so the app's join walks the table's key from each hit; the default thousand makes it scan the
          -- table whole, which row-level security leaves to a filter.
          language plpgsql stable security definer set search_path = {{schema}}, pg_temp rows 20
          as $$
          declare g record; v_tokens text[]; v_emails text[]; v_all boolean; v_scope text; v_phone text; v_typos text;
            v_limit integer := least(greatest(coalesce(p_limit, {{Searches.Cap}}), 1), {{Searches.Ceiling}});
            v_strictness constant text[] := array['forgiven', 'fewer', 'none'];
          begin
            if p_typos is not null and not p_typos = any (v_strictness) then
              raise exception using errcode = '{{SearchInputState}}', message = 'A search forgives typos as forgiven, fewer or none.';
            end if;
            if p_table is null or p_text is null then return; end if;
            if pg_catalog.char_length(p_text) > {{SearchTextLimit}} then
              raise exception using errcode = '{{SearchInputState}}', message = 'A search is at most {{SearchTextLimit}} characters.';
            end if;
            v_tokens := {{schema}}.levee_search_tokens(p_text);
            if pg_catalog.cardinality(v_tokens) > {{SearchWordLimit}} then
              raise exception using errcode = '{{SearchInputState}}', message = 'A search is at most {{SearchWordLimit}} words.';
            end if;
            select i.id, i.state, i.isolation into g from {{schema}}.{{SearchIndexTable}} i where i.relation = p_table::oid
              order by i.state = 'ready' desc, i.id desc limit 1;
            if not found then
              raise exception using errcode = 'LVS03', message = format('%s isn''t searched.', p_table),
                hint = 'Fix: e.HasSearch(...) in the model, then dotnet ef migrations add, which writes migrationBuilder.EnableDeclaredSearch(TargetModel) into its Up.';
            end if;
            if g.state <> 'ready' then
              raise exception using errcode = '{{SearchFillingState}}', message = format('%s''s search is still being filled.', p_table);
            end if;
            if not has_table_privilege(session_user, p_table, 'select') then
              raise exception using errcode = '42501', message = format('permission denied for table %s', p_table);
            end if;
            -- Read in the caller's snapshot: a policy, or the table's row-level security, replaced since it was taken is refused,
            -- never compared as it was.
            if {{schema}}.levee_search_isolation(p_table) is distinct from g.isolation
               or exists (select 1 from (select p.xmax from pg_catalog.pg_policy p where p.polrelid = p_table
                                         union all select c.xmax from pg_catalog.pg_class c where c.oid = p_table) x
                          where not x.xmax = '0'::xid and {{schema}}.levee_search_replaced(x.xmax)) then
              raise exception using errcode = 'LVS04', message = format('%s''s isolation changed since its search was installed, so its search can''t say what the caller may read.', p_table),
                hint = 'Fix: migrationBuilder.EnableDeclaredSearch(TargetModel) in a migration after the one that changed it.';
            end if;
            if pg_catalog.cardinality(v_tokens) = 0 then return; end if;
            v_all := {{schema}}.levee_platform();
            v_scope := nullif({{schema}}.levee_scope(), '');
            if not v_all and v_scope is null then return; end if;
            -- Folded first, as the value is, so a phone typed in full-width punctuation is one.
            if {{schema}}.levee_search_fold(p_text) collate {{SearchCollation}} ~ E'^[\\s[:digit:]+().-]+$' then
              v_phone := {{schema}}.levee_search_identifier('phone', p_text);
            end if;
            -- Each word typed as an address too, so the row's email can stand for that word among the others.
            if pg_catalog.cardinality(v_tokens) > 1 and pg_catalog.strpos(p_text, '@') > 0 then
              v_emails := {{schema}}.levee_search_token_emails(p_text);
              if pg_catalog.cardinality(v_emails) <> pg_catalog.cardinality(v_tokens) then v_emails := null; end if;
            end if;
            -- Declared by the newest generation, the table's declaration now, even while an older one answers until it's filled.
            v_typos := v_strictness[greatest(pg_catalog.array_position(v_strictness,
                         (select i.typos from {{schema}}.{{SearchIndexTable}} i where i.relation = p_table::oid order by i.id desc limit 1)),
                         coalesce(pg_catalog.array_position(v_strictness, p_typos), 1))];
            return query execute format('select f.key::text, f.rank, f.more from {{schema}}.%I($1, $2, $3, $4, $5, $6, $7, $8, $9) f', 'levee_search_' || g.id || '_find')
              using v_all, v_scope, v_tokens, v_emails, {{schema}}.levee_search_identifier('email', p_text), {{schema}}.levee_search_identifier('code', p_text), v_phone, v_limit, v_typos;
          exception when undefined_table or undefined_function then
            -- A generation dropped as a rebuild began, after this caller's snapshot named it.
            raise exception using errcode = '{{SearchFillingState}}', message = format('%s''s search is being rebuilt.', p_table);
          end $$;
        revoke all on function {{schema}}.levee_search(regclass, text, integer, text) from public;

        -- The same answer typed by the key, as the app's context reads it. Not inlined: a cast of the key in the app's join is no
        -- leakproof function, so Postgres wouldn't take it to the table's index under row-level security, and would scan the table.
        {{string.Join("\n", Searches.KeyTypes.Values.Select(type => $"""
        drop function if exists {schema}.levee_search_{type}(text, text, integer);
        drop function if exists {schema}.levee_search_{type}(text, text, integer, text);
        create function {schema}.levee_search_{type}(p_table text, p_text text, p_limit integer, p_typos text default null)
          returns table(key {type}, rank integer, truncated boolean) language plpgsql stable rows 20
          as $$ begin return query select h.key::{type}, h.rank, h.truncated from {schema}.levee_search(p_table::regclass, p_text, p_limit, p_typos) h; end $$;
        """))}}

        -- What a Host's start asks: for each table it declares searched (as 'relation|definition'), what isn't as its declaration
        -- needs it; and each table it maps but doesn't declare searched that's searched here.
        create or replace function {{schema}}.levee_search_problems(p_declared text[], p_unsearched text[]) returns setof text
          language plpgsql stable security definer set search_path = {{schema}}, pg_temp
          as $$
          declare d text; v_table regclass; g record; v_op text; v_type integer;
          begin
            foreach d in array coalesce(p_declared, '{}') loop
              v_table := to_regclass(split_part(d, '|', 1));
              if v_table is null then
                return next split_part(d, '|', 1) || ': no such table';
                continue;
              end if;
              select i.id, i.definition, i.state, i.isolation, i.key_column, i.columns, i.types into g from {{schema}}.{{SearchIndexTable}} i where i.relation = v_table::oid order by i.id desc limit 1;
              -- A generation filling beside a ready one is answered by that one meanwhile.
              if not found then
                return next v_table::text || ': no search installed';
                continue;
              end if;
              if g.definition <> substr(d, length(split_part(d, '|', 1)) + 2) then
                return next v_table::text || ': installed for another declaration';
              end if;
              if g.state <> 'ready' and not exists (select 1 from {{schema}}.{{SearchIndexTable}} i where i.relation = v_table::oid and i.state = 'ready') then
                return next v_table::text || ': still filling';
              end if;
              if {{schema}}.levee_search_isolation(v_table) is distinct from g.isolation then
                return next v_table::text || ': its isolation changed since its search was installed';
              end if;
              if {{schema}}.levee_search_typed(g.id) is distinct from {{schema}}.levee_search_types(v_table, g.columns) then
                return next v_table::text || ': a searched column''s type changed since its search was installed';
              end if;
              if not {{schema}}.levee_search_keyed(v_table, g.key_column) then
                return next v_table::text || ': its key ' || g.key_column || ' isn''t unique and checked at once (Fix: a primary key on it that isn''t deferrable, as EF Core makes one)';
              end if;
              return query select v_table::text || ': ' || u from {{schema}}.{{SearchIndexTable}} i, {{schema}}.levee_search_unheld(i.id) u
                where i.relation = v_table::oid;
            end loop;
            -- Only a table the Host's model maps: one it doesn't is another model's to declare.
            for v_table in select i.relation::regclass from {{schema}}.{{SearchIndexTable}} i
                           where i.relation in (select to_regclass(x)::oid from unnest(coalesce(p_unsearched, '{}')) x where to_regclass(x) is not null) loop
              return next v_table::text || ': searched, but not declared searched';
            end loop;
          end $$;
        revoke all on function {{schema}}.levee_search_problems(text[], text[]) from public;

        -- Fills every generation still filling, a batch per transaction: called at the top level, never inside one.
        create or replace procedure {{schema}}.levee_search_fill() language plpgsql
          as $$
          declare g record; v_done boolean; v_waits integer; v_notice text; v_cleared integer; v_start timestamptz;
          begin
            for g in select i.id from {{schema}}.{{SearchIndexTable}} i where i.state = 'filling' order by i.id loop
              v_waits := 0;
              loop
                -- The fill gives way to the app's writes: a lock it would wait on past a moment ends the batch, undone, to be done
                -- again after a pause, so it's never the one an app's transaction waits behind, nor a deadlock's survivor.
                begin
                  perform pg_catalog.set_config('lock_timeout', '100ms', true);
                  execute format('select {{schema}}.%I()', 'levee_search_' || g.id || '_fill') into v_done;
                exception
                  when undefined_function then
                    -- Its generation dropped meanwhile (a later declaration replaced it); anything else missing is an error.
                    if exists (select 1 from {{schema}}.{{SearchIndexTable}} i where i.id = g.id) then raise; end if;
                    v_done := true;
                  when lock_not_available or deadlock_detected or serialization_failure then
                    v_done := null;
                end;
                commit;
                exit when v_done;
                -- Analyzed as it grows, and once whole before it's ready, each time in a transaction of its own holding no row,
                -- so writes meanwhile aren't left on plans made for a table near empty. A table it can't lock now is a wait.
                if not v_done then
                  begin
                    if not {{schema}}.levee_search_analyze(g.id) then v_done := null; end if;
                  exception
                    when undefined_table then
                      null;
                    when deadlock_detected or serialization_failure then
                      v_done := null;
                  end;
                  commit;
                end if;
                if v_done is null then
                  v_waits := v_waits + 1;
                  if v_waits = 1 then
                    select case when i.swept
                                then format('Levee''s search of %s is filled but for %s rows open transactions hold; it waits for them, holding nothing.',
                                            i.relation::regclass, pg_catalog.cardinality(i.passed))
                                else format('Levee''s search of %s has passed over %s rows open transactions hold, as many as it will; it waits for some to be let go before filling on, holding nothing.',
                                            i.relation::regclass, pg_catalog.cardinality(i.passed)) end
                      into v_notice from {{schema}}.{{SearchIndexTable}} i where i.id = g.id and pg_catalog.cardinality(i.passed) > 0;
                    if v_notice is not null then raise notice '%', v_notice; end if;
                  end if;
                  -- Committed first, so the pause holds no lock and no snapshot older than itself.
                  perform pg_catalog.pg_sleep(least(0.02 * v_waits, 1));
                else
                  v_waits := 0;
                end if;
              end loop;
            end loop;
            -- Then every ready generation that outgrew its statistics analyzed (one a migration couldn't, or written from empty
            -- since), each in a transaction of its own.
            for g in select i.id from {{schema}}.{{SearchIndexTable}} i where i.state = 'ready' order by i.id loop
              begin
                perform {{schema}}.levee_search_analyze(g.id);
              exception when undefined_table or deadlock_detected or serialization_failure then
                null;
              end;
              commit;
            end loop;
            -- Then every generation's loose copies judged again, each entry once, a batch a transaction, giving way as the fill does:
            -- what a contended delete left, the word still kept, until a write or this could judge it.
            v_start := pg_catalog.clock_timestamp();
            for g in select i.id from {{schema}}.{{SearchIndexTable}} i order by i.id loop
              v_waits := 0;
              loop
                begin
                  perform pg_catalog.set_config('lock_timeout', '100ms', true);
                  execute format('select {{schema}}.%I(1000, $1)', 'levee_search_' || g.id || '_tidy') using v_start into v_cleared;
                exception
                  when undefined_function then
                    if exists (select 1 from {{schema}}.{{SearchIndexTable}} i where i.id = g.id) then raise; end if;
                    v_cleared := 0;
                  when lock_not_available or deadlock_detected or serialization_failure then
                    v_cleared := null;
                end;
                commit;
                exit when v_cleared = 0;
                if v_cleared is null then
                  v_waits := v_waits + 1;
                  perform pg_catalog.pg_sleep(least(0.02 * v_waits, 1));
                end if;
              end loop;
            end loop;
          end $$;
        revoke all on procedure {{schema}}.levee_search_fill() from public;
        revoke all on function {{schema}}.levee_search_drop(integer) from public;
        revoke all on function {{schema}}.levee_search_isolation(regclass) from public;
        {{SearchGenerations(schema)}}
        -- Every generation's code brought up to this release, whichever model declares it: one an earlier build wrote, still
        -- answering while its replacement fills or of a table this migration doesn't declare, would rank as that build did, and
        -- its fill would mark it ready unanalyzed.
        do $levee$
        declare g record;
        begin
          for g in select i.id from {{schema}}.{{SearchIndexTable}} i
                   where exists (select 1 from pg_catalog.pg_class c where c.oid = i.relation) and {{schema}}.levee_search_shaped(i.id)
                   order by i.id loop
            perform {{schema}}.levee_search_code(g.id);
          end loop;
        end $levee$;
        do $levee$
        begin
          if to_regprocedure('{{schema}}.levee_runtime()') is not null then
            execute format('grant execute on function {{schema}}.levee_search(regclass, text, integer, text), {{schema}}.levee_search_problems(text[], text[]) to %I', {{schema}}.levee_runtime());
          end if;
        end $levee$;
        """;

    /// <summary>
    /// Part of <see cref="Upgrade"/>: where a table is searched, Levee's search functions and every generation's code brought up
    /// to this release in place, its words and a fill's progress left as they are. Nothing where nothing is searched.
    /// </summary>
    private static string SearchUpgrade(string schema) => $$"""
        do $levee_search_upgrade$
        declare v_was text;
        begin
          if to_regclass('{{schema}}.{{SearchIndexTable}}') is not null then
            v_was := {{SearchCode(schema)}};
            execute $levee_search_functions${{SearchFunctions(schema)}}$levee_search_functions$;
            perform {{schema}}.levee_search_upgrade();
            if {{SearchCode(schema)}} is distinct from v_was and to_regprocedure('{{schema}}.levee_read_generation_count(text)') is not null then
              perform {{schema}}.levee_read_generation_count('');
            end if;
          end if;
        end $levee_search_upgrade$;
        """;

    /// <summary>
    /// The text of every search function there, so a declaration or an upgrade that rewrote one (another strictness, another
    /// release's matching) is told from a replay that changed nothing.
    /// </summary>
    private static string SearchCode(string schema) =>
        "coalesce((select pg_catalog.md5(pg_catalog.string_agg(p.oid::pg_catalog.regprocedure::text || p.prosrc, '' order by p.oid::pg_catalog.regprocedure::text)) "
        + $"from pg_catalog.pg_proc p where p.pronamespace = '{schema}'::pg_catalog.regnamespace and p.proname like 'levee\\_search%'), '')";

    /// <summary>
    /// One searched table, by Levee's installer of it (<c>levee_search_install</c>): refused unless it's an ordinary table one
    /// scope's, exactly as <see cref="Isolation"/> holds it; a new generation where its declaration's stored terms, or its
    /// isolation, changed; its code brought up to this release where only that did.
    /// </summary>
    private static string SearchTable(ResolvedSearch search, string schema)
    {
        static string Literal(string text) => "'" + text.Replace("'", "''", StringComparison.Ordinal) + "'";
        var relation = Relation(search.Relation, "table");
        var probe = $"{Platform(schema)} or {Keyed("@@scope@@", $"{schema}.levee_scope()")}";
        // A block, not a select: an idempotent script runs each migration's statements inside PL/pgSQL of its own.
        return $"do $levee$ begin perform {schema}.levee_search_install({Literal(relation)}::regclass, {Literal(search.Definition)}, {Literal(search.Key)}, "
            + $"{Literal(search.Typos.ToString().ToLowerInvariant())}, array[{string.Join(", ", search.Fields.Select(f => f.Number))}]::smallint[], "
            + $"array[{string.Join(", ", search.Fields.Select(f => Literal(f.Kind.ToString().ToLowerInvariant())))}]::text[], "
            + $"array[{string.Join(", ", search.Fields.Select(f => Literal(f.Column)))}]::text[], {Literal(probe)}); end $levee$;";
    }

    /// <summary>
    /// What makes and keeps the generations: the installer, the maker of a generation's tables and triggers, the writer of its
    /// code (from its registry row alone, so an upgrade brings it to this release with no model and no refill), and the
    /// upgrade of every generation there. Part of <see cref="SearchFunctions"/>.
    /// </summary>
    private static string SearchGenerations(string schema)
    {
        var prefix = $"{schema}.levee_search_@@id@@";
        return $$"""
        -- A generation's code, written again from its registry row: everything but its tables and their triggers, which keep
        -- pointing at it as it's replaced. Nothing it stores changes, so nothing is filled again.
        create or replace function {{schema}}.levee_search_code(p_id integer) returns void language plpgsql set search_path = {{schema}}, pg_temp
          as $code$
          declare g record; v_words text; v_identifiers text; v_compared text; v_emailed text; v_identified text; v_joins text; v_splits text; v_matched text;
            v_found text; v_parted text; v_find text; v_code text;
          begin
            select i.* into g from {{schema}}.{{SearchIndexTable}} i where i.id = p_id;
            -- Cast, so a whole number's digits are its words; a text column's value is its own.
            v_words := coalesce((select string_agg(case when f.k = 'emailname'
                                   then format('select t, %s::smallint from unnest({{schema}}.levee_search_words({{schema}}.levee_search_email_name(r.%I::text))) t', f.n, f.c)
                                   else format('select t, %s::smallint from unnest({{schema}}.levee_search_words(r.%I::text)) t', f.n, f.c) end, ' union all ' order by f.o)
                                 from unnest(g.numbers, g.kinds, g.columns) with ordinality f(n, k, c, o) where f.k in ('words', 'emailname')), 'select null::text, null::smallint where false');
            -- Each value normalised once: offset 0 keeps the planner from repeating the call in the filter on it.
            v_identifiers := coalesce((select case when count(*) > 0 then format('select v.field, {{schema}}.levee_search_identifier(v.kind, v.raw) from (values %s) v(field, kind, raw) where v.raw is not null offset 0',
                                         string_agg(format('(%s::smallint, %L, r.%I)', f.n, f.k, f.c), ', ' order by f.o)) end
                                       from unnest(g.numbers, g.kinds, g.columns) with ordinality f(n, k, c, o) where f.k not in ('words', 'emailname')), 'select null::smallint, null::text where false');
            -- A row's key, scope and searched values, byte for byte: an update that changes none of them leaves its words as they are.
            v_compared := format('x.%I::text collate "C", x.%I::text collate "C"', g.key_column, g.scope_column)
              || coalesce((select string_agg(format(', x.%I::text collate "C"', c), '' order by c) from (select distinct c from unnest(g.columns) c) d), '');
            -- A word typed as an address, found whole in an email field: that word matched, exactly.
            v_emailed := coalesce((select string_agg(format(' union all select k.key, q.i@@one@@, 0 from q join {{prefix}}_keys k on @@k@@ and k.field = %s and k.value = q.email', f.n), '' order by f.o)
                                   from unnest(g.numbers, g.kinds, g.columns) with ordinality f(n, k, c, o) where f.k = 'email'), '');
            v_identified := (select string_agg(format('select k.key, 0 from {{prefix}}_keys k where @@k@@ and k.field = %s and k.value = p_%s collate "C"', f.n, f.k)
                 || case when f.k = 'phone' then format(' union all select k.key, 1 from {{prefix}}_keys k where @@k@@ and k.field = %s and pg_catalog.char_length(p_phone) between 7 and 32 and k.value > p_phone collate "C" and k.value < (p_phone || pg_catalog.chr(1114111)) collate "C"', f.n) else '' end,
                 ' union all ' order by f.o)
               from unnest(g.numbers, g.kinds, g.columns) with ordinality f(n, k, c, o) where f.k not in ('words', 'emailname'));
            -- Two neighbouring words typed for one stored word: never joined between two digits, which would make one number of two,
            -- nor past a word's 64 characters, where the second would count for nothing; a prefix where the second is the last word
            -- and could be one alone. One range either way, which the index reads: up to the word and the character past it, which
            -- holds nothing but the word, or up to the last character, which holds every word it begins.
            v_joins := $joins$select j.i, d.scope, d.term from (
                            select q.i, (q.tok || n.tok) collate "C" as tok,
                              (q.tok || n.tok || pg_catalog.chr(case when n.last and pg_catalog.char_length(n.tok) >= 2 then 1114111 else 1 end)) collate "C" as until
                            from q join q n on n.i = q.i + 1
                            where pg_catalog.char_length(q.tok) + pg_catalog.char_length(n.tok) <= 64
                              and not (pg_catalog.right(q.tok, 1) collate {{SearchCollation}} ~ '[[:digit:]]' and pg_catalog.left(n.tok, 1) collate {{SearchCollation}} ~ '[[:digit:]]')
                          ) j join {{prefix}}_words d on @@d@@ and d.term >= j.tok and d.term < j.until$joins$;
            -- One typed word for two words of the scope: its first part and the rest, two words, each three characters or more,
            -- never cut between two digits, the letters' side four or more where letters meet digits (a code's prefix is no word of
            -- its own), the rest a prefix as the last word.
            v_splits := $splits$select distinct s.i, s.scope, s.a, e.term as b from (
                          select distinct s.i, d.scope, s.a, s.b, s.until from (
                            select q.i, pg_catalog.left(q.tok, c.n) collate "C" as a, pg_catalog.substr(q.tok, c.n + 1) collate "C" as b,
                              (pg_catalog.substr(q.tok, c.n + 1) || pg_catalog.chr(case when q.last then 1114111 else 1 end)) collate "C" as until
                            from q cross join lateral (
                              select g.n, pg_catalog.substr(q.tok, g.n, 1) collate {{SearchCollation}} ~ '[[:digit:]]' as before,
                                pg_catalog.substr(q.tok, g.n + 1, 1) collate {{SearchCollation}} ~ '[[:digit:]]' as after
                              from pg_catalog.generate_series(3, pg_catalog.char_length(q.tok) - 3) g(n)) c
                            where not (c.before and c.after)
                              and (c.before = c.after or case when c.before then pg_catalog.char_length(q.tok) - c.n else c.n end >= 4)
                          ) s join {{prefix}}_words d on @@d@@ and d.term = s.a
                        ) s join {{prefix}}_words e on e.scope = s.scope and e.term >= s.b and e.term < s.until and e.term <> s.a$splits$;
            -- Each word's matches, by how: exactly, as the last word's prefix, inside a word, within its allowance.
            v_matched := $matched$select q.i, d.scope, d.term, 0 as cls from q join {{prefix}}_words d on @@d@@ and d.term = q.tok
                          union all
                          select q.i, d.scope, d.term, 1 from q join {{prefix}}_words d on @@d@@ and d.term > q.tok and d.term < q.tok || pg_catalog.chr(1114111)
                            where q.last and pg_catalog.char_length(q.tok) >= 2
                          union all
                          -- A typo's class: two a mistake, one more where it changes the first letter, which people seldom mistype.
                          select q.i, d.scope, d.term, case when pg_catalog.strpos(d.term, q.tok) > 0 then 2
                            else 1 + 2 * {{schema}}.levee_search_distance(d.term, q.tok, q.k) + (pg_catalog.left(d.term, 1) <> pg_catalog.left(q.tok, 1))::integer end
                            from q join {{prefix}}_words d on @@d@@
                            where d.term <> q.tok and ((pg_catalog.char_length(q.tok) >= 3 and pg_catalog.strpos(d.term, q.tok) > 0)
                              or (q.k > 0 and d.term collate {{SearchCollation}} !~ '[[:digit:]]' and pg_catalog.char_length(d.term) between pg_catalog.char_length(q.tok) - q.k and pg_catalog.char_length(q.tok) + q.k
                                  and {{schema}}.levee_search_near(d.term, q.tok, q.k) and {{schema}}.levee_search_distance(d.term, q.tok, q.k) <= q.k))$matched$;
            -- Each word's best match, summed, where every word has one.
            v_found := concat_ws(' union all ',
              case when g.kinds && array['words', 'emailname'] then replace(replace($words$(select h.key, 2 + sum(h.cls)::integer as rank from (
                      select m.key, m.i, min(m.cls) as cls from (select p.key, b.i, b.cls from (
                        select w.i, w.scope, w.term, min(w.cls) as cls from (
                          @@matched@@
                        ) w group by w.i, w.scope, w.term
                      ) b join {{prefix}}_terms p on p.scope = b.scope and p.term = b.term@@emailed@@) m
                      group by m.key, m.i order by m.key desc, m.i
                    ) h group by h.key having count(*) = pg_catalog.cardinality(p_tokens) order by h.key desc)$words$, '@@matched@@', v_matched), '@@emailed@@', replace(v_emailed, '@@one@@', '')) end,
              v_identified);
            -- Where a word may be split or two joined: each match covers one typed word, or two neighbours (a joined word), at a cost,
            -- and a row's words cost the cheapest way to cover every typed word once. Where nothing was joined, that's each word's
            -- best, summed; two words joined, the cheaper of that and the join's 2; otherwise levee_search_cover reads it packed in one
            -- integer: each word's cost (at most 6) in four bits at its place, a bit for each word matched alone, one for each join.
            v_parted := concat_ws(' union all ',
              case when g.kinds && array['words', 'emailname'] then replace(replace(replace(replace($words$(select h.key, 2 + case
                          when pg_catalog.bit_or(h.packed) < (1::bigint << 50) then pg_catalog.sum(h.cls)::integer
                          when pg_catalog.cardinality(p_tokens) = 2 then least(case when count(*) = 3 then pg_catalog.sum(h.cls)::integer end, 2)
                          else {{schema}}.levee_search_cover(pg_catalog.cardinality(p_tokens), pg_catalog.bit_or(h.packed)) end as rank
                      from (
                      select m.key, m.i, min(m.cls) as cls,
                        case when m.width = 1 then (min(m.cls)::bigint << (4 * m.i)) | (1::bigint << (40 + m.i)) else 1::bigint << (50 + m.i) end as packed
                      from (select p.key, b.i, b.width, b.cls from (
                        select w.i, w.width, w.scope, w.term, min(w.cls) as cls from (
                          select x.i, 1, x.scope, x.term, x.cls from (@@matched@@) x
                          union all
                          -- A join covers both its words for 2, which the cover adds.
                          select x.i, 2, x.scope, x.term, 0 from (@@joins@@) x
                        ) w(i, width, scope, term, cls) group by w.i, w.width, w.scope, w.term
                      ) b join {{prefix}}_terms p on p.scope = b.scope and p.term = b.term
                      union all
                      -- A split for 2, where both its words are the row's: their postings read at once and grouped by key, the two
                      -- terms told apart, so neither is probed for every posting of the other.
                      select p.key, s.i, 1, 2 from (@@splits@@) s join {{prefix}}_terms p on p.scope = s.scope and p.term = any (array[s.a, s.b])
                      group by p.key, s.i, s.a, s.b having count(distinct p.term) = 2@@emailed@@) m
                      group by m.key, m.i, m.width order by m.key desc, m.i, m.width
                    ) h group by h.key
                    having case when pg_catalog.bit_or(h.packed) < (1::bigint << 50) then count(*) = pg_catalog.cardinality(p_tokens)
                                when pg_catalog.cardinality(p_tokens) = 2 then true
                                else {{schema}}.levee_search_cover(pg_catalog.cardinality(p_tokens), pg_catalog.bit_or(h.packed)) is not null end
                    order by h.key desc)$words$, '@@matched@@', v_matched), '@@joins@@', v_joins), '@@splits@@', v_splits), '@@emailed@@', replace(v_emailed, '@@one@@', ', 1')) end,
              v_identified);

            v_find := $find$return query
                with q as (
                  select t.tok collate "C" as tok, t.i::integer as i, t.i = pg_catalog.cardinality(p_tokens) as last, {{schema}}.levee_search_allowance(t.tok, p_typos) as k,
                    p_emails[t.i] collate "C" as email
                  from unnest(p_tokens) with ordinality as t(tok, i)
                ),
                hit as (
                  select a.key, min(a.rank) as rank from (
                    @@found@@
                  ) a group by a.key order by a.key desc
                ),
                -- Ties by the highest key first, in the key column's own collation, which the key's copies here are declared in. A
                -- bounded sort keeps only the best, the one past them saying there were more; every grouping above is ordered by the
                -- key descending, so Postgres sorts once and the bounded sort meets ties in order.
                top as (select hit.key, hit.rank from hit order by hit.rank, hit.key desc limit p_limit + 1),
                win as (select t.key, t.rank from (select t.key, t.rank, row_number() over (order by t.rank, t.key desc) as n from top t) t where t.n <= p_limit),
                -- Defence in depth: each candidate re-read from the table under its own policy, in the caller's scope and snapshot.
                kept as (select w.key, w.rank from win w where exists (select 1 from @@relation@@ s where s.@@key@@ = w.key)),
                -- Past the cap, or a candidate the re-read dropped: rows a page could have shown may be missing, and it says so,
                -- with a row of no key when none is left to say it.
                flag as (select (select count(*) from top) > p_limit or (select count(*) from win) > (select count(*) from kept) as more)
                select k.key, k.rank, f.more from kept k, flag f
                union all
                select null, null, true from flag f where f.more and not exists (select 1 from kept)
                order by 2 nulls last, 1 desc;$find$;
            -- Split and joined words read only where the scope has words to split a typed word into or two to join into, asked first in
            -- a few probes of its words: a search with none is read with no such bookkeeping, as one before them was.
            v_find := 'if exists (with q as (select t.tok collate "C" as tok, t.i::integer as i, t.i = pg_catalog.cardinality(p_tokens) as last '
              || 'from unnest(p_tokens) with ordinality as t(tok, i)) select from (' || v_joins || ') j union all select from (' || v_splits || ') s) then '
              || replace(v_find, '@@found@@', v_parted) || ' else ' || replace(v_find, '@@found@@', v_found) || ' end if;';
            v_code := replace(replace(replace(replace(replace(replace($template$            -- Writes the words and identifiers of p_keys' current rows in place of what they had, read with every scope's rows
            -- visible (a write's own scope can't see a row an app's trigger moved), and keeps the copies of each word a search
            -- reads by in step. A word has copies, not one row, so two writers giving a scope the same new word never meet. Every
            -- posting written holds the copy it names for key share until its writer commits; a copy left with no posting is dropped
            -- where that can be judged without waiting, and recorded loose where it can't. No write waits on another over a word.
            create or replace function {{prefix}}_rows(p_keys @@type@@[]) returns void language plpgsql
              set search_path = {{schema}}, pg_temp
              as $sync$
              declare v_scope text[]; v_term text[]; v_field smallint[]; v_key @@type@@[];
                v_ns text[]; v_nt text[]; v_nf smallint[]; v_nk @@type@@[]; v_gs text[]; v_gt text[]; v_gid bigint[]; v_used bigint[] := '{}';
                v_hs text[]; v_ht text[]; v_hid bigint[]; v_ls text[]; v_lt text[]; v_lid bigint[]; v_held tid[]; v_state text;
              begin
                if p_keys is null or pg_catalog.cardinality(p_keys) = 0 then return; end if;
                -- A snapshot older than a batch of the fill, or than the generation itself, can't see the postings written since: its
                -- write would leave them. Contention, retried with a newer snapshot; the fill gives way to whoever holds the row.
                if pg_catalog.current_setting('transaction_isolation') <> 'read committed' then
                  select i.state into v_state from {{schema}}.{{SearchIndexTable}} i where i.id = @@id@@;
                  if not found then
                    raise exception using errcode = '40001', message = 'could not serialize access: the table''s search was made since this transaction''s snapshot';
                  end if;
                  if v_state = 'filling' then
                    perform 1 from {{schema}}.{{SearchIndexTable}} i where i.id = @@id@@ for key share;
                  end if;
                  -- A posting of these keys the snapshot still shows, deleted since by a writer that committed (its row deleted, and
                  -- the key used again here): a serialization failure, never a posting taken as still there. Its fate is settled
                  -- by now: a key is used again only once the old row's deleter has finished, the table's unique key waiting for it
                  -- (the installer refuses a key that isn't checked at once).
                  if exists (select 1 from {{prefix}}_terms p where p.key = any (p_keys@@keycoll@@) and not p.xmax = '0'::xid
                               and pg_catalog.pg_xact_status({{schema}}.levee_search_xid8(p.xmax)) = 'committed') then
                    raise exception using errcode = '40001', message = 'could not serialize access: a row of this key was deleted since this transaction''s snapshot';
                  end if;
                end if;
                delete from {{prefix}}_keys k where k.key = any (p_keys@@keycoll@@);
                select coalesce(array_agg(f.s), '{}'), coalesce(array_agg(f.t), '{}'), coalesce(array_agg(f.fd), '{}'), coalesce(array_agg(f.k), '{}')
                  into v_scope, v_term, v_field, v_key
                  from (select distinct coalesce(r.@@scope@@::text, '') as s, w.term as t, w.field as fd, r.@@key@@ as k from @@relation@@ r
                        cross join lateral (@@words_of@@) w(term, field)
                        where r.@@key@@ = any (p_keys@@keycoll@@) and w.term is not null) f;
                -- Only what changed is written (a key compared byte for byte too, as it's answered): a posting kept is left untouched,
                -- so it still tells another writer its word is in use. Rows just inserted are diffed alike, which also leaves alone
                -- what a write nested in their statement (an app's trigger) kept already.
                with fresh as (select f.s collate "C" as s, f.t collate "C" as t, f.fd, f.k@@keycoll@@ as k, f.k::text collate "C" as kb
                               from unnest(v_scope, v_term, v_field, v_key) f(s, t, fd, k)),
                old as (select p.scope as s, p.term as t, p.field as fd, p.key as k, p.key::text collate "C" as kb from {{prefix}}_terms p where p.key = any (p_keys@@keycoll@@)),
                -- Restricted to p_keys as old is, though the join implies it, so even a plan cached while the table was small
                -- finds these keys' postings by their index rather than scanning the table.
                gone as (delete from {{prefix}}_terms p using (select * from old except select * from fresh) g
                         where p.key = any (p_keys@@keycoll@@) and p.scope = g.s and p.term = g.t and p.field = g.fd and p.key = g.k and p.key::text collate "C" = g.kb
                         returning p.scope, p.term, p.word),
                made as (select * from fresh except select * from old)
                select m.s, m.t, m.fd, m.k, g.s, g.t, g.id into v_ns, v_nt, v_nf, v_nk, v_gs, v_gt, v_gid
                  from (select coalesce(array_agg(made.s), '{}') as s, coalesce(array_agg(made.t), '{}') as t, coalesce(array_agg(made.fd), '{}') as fd,
                               coalesce(array_agg(made.k), '{}') as k from made) m,
                       (select coalesce(array_agg(d.scope), '{}') as s, coalesce(array_agg(d.term), '{}') as t, coalesce(array_agg(d.word), '{}') as id
                          from (select distinct gone.scope, gone.term, gone.word from gone) d) g;
                insert into {{prefix}}_keys (scope, field, value, key)
                select distinct coalesce(r.@@scope@@::text, ''), i.field, i.value, r.@@key@@ from @@relation@@ r
                  cross join lateral (@@identifiers_of@@) i(field, value)
                  where r.@@key@@ = any (p_keys@@keycoll@@) and i.value is not null;
                if pg_catalog.cardinality(v_nt) > 0 then
                  -- For each word a new posting needs, the lowest copy no removal is deciding (locked for update), held for key share:
                  -- the only copy its postings name, so no other is held. Never waited on; a word with none free gets a copy of its own.
                  select coalesce(array_agg(w.s), '{}'), coalesce(array_agg(w.t), '{}'), coalesce(array_agg(h.id), '{}') into v_hs, v_ht, v_hid
                    from (select distinct u.s collate "C" as s, u.t collate "C" as t from unnest(v_ns, v_nt) u(s, t) order by 1, 2) w
                    cross join lateral (select d.id from {{prefix}}_words d where d.scope = w.s and d.term = w.t
                                        order by d.id limit 1 for key share skip locked) h;
                  with want as (select u.s collate "C" as s, u.t collate "C" as t from unnest(v_ns, v_nt) u(s, t)),
                  copied as (insert into {{prefix}}_words (scope, term)
                             select n.s, n.t from (select want.s, want.t from want except select h.s collate "C", h.t collate "C" from unnest(v_hs, v_ht) h(s, t)) n
                             order by 1, 2 returning scope, term, id),
                  copy as (select c.s, c.t, min(c.id) as id from (
                             select h.s collate "C", h.t collate "C", h.id from unnest(v_hs, v_ht, v_hid) h(s, t, id)
                             union all select copied.scope, copied.term, copied.id from copied) c(s, t, id) group by c.s, c.t),
                  added as (insert into {{prefix}}_terms (scope, term, field, key, word)
                            select n.s, n.t, n.fd, n.k, copy.id from unnest(v_ns, v_nt, v_nf, v_nk) n(s, t, fd, k)
                              join copy on copy.s = n.s collate "C" and copy.t = n.t collate "C"
                            returning word)
                  select coalesce(array_agg(distinct added.word), '{}') into v_used from added;
                end if;
                -- Each copy a posting was taken from (and none was given), judged alone: these postings named it, so this snapshot
                -- sees it. One with another posting untouched (xmax 0: committed, and nobody has deleted it or begun to) is in use:
                -- whoever deletes that posting judges it then. The rest may be empty now. Under read committed, one no other
                -- writer holds is locked for update, skipping any held, and dropped if no posting names it, judged in a statement
                -- begun after the lock (an adder holds the copy it names until it commits, so none can appear meanwhile). Any
                -- other, held or with postings still being deleted, and every one under repeatable read, whose snapshot can't see a
                -- posting added since, is recorded loose for a later write to judge. Nothing here waits.
                if pg_catalog.cardinality(v_gid) > 0 then
                  select coalesce(array_agg(g.s), '{}'), coalesce(array_agg(g.t), '{}'), coalesce(array_agg(g.id), '{}') into v_ls, v_lt, v_lid
                    from unnest(v_gs, v_gt, v_gid) g(s, t, id)
                    where not g.id = any (v_used)
                      and not exists (select 1 from {{prefix}}_terms p where p.scope = g.s collate "C" and p.term = g.t collate "C" and p.word = g.id
                                        and {{schema}}.levee_search_live(p.xmax));
                  if pg_catalog.cardinality(v_lid) > 0 then
                    if pg_catalog.current_setting('transaction_isolation') = 'read committed' then
                      -- Each copy looked up by its whole key, and those held dropped by where they are (held, so they stay there), so
                      -- even a plan cached while the table was small reads none but these, as the diff above does.
                      select coalesce(array_agg(h.ctid), '{}') into v_held from (
                        select l.s, l.t, l.id from unnest(v_ls, v_lt, v_lid) l(s, t, id) order by l.s collate "C", l.t collate "C", l.id) l
                        cross join lateral (select d.ctid from {{prefix}}_words d where d.scope = l.s collate "C" and d.term = l.t collate "C" and d.id = l.id
                                            for update of d skip locked) h;
                      with dropped as (
                        delete from {{prefix}}_words d where d.ctid = any (v_held)
                            and not exists (select 1 from {{prefix}}_terms p where p.scope = d.scope and p.term = d.term and p.word = d.id)
                          returning d.id)
                      insert into {{prefix}}_loose (scope, term, id)
                      select l.s, l.t, l.id from unnest(v_ls, v_lt, v_lid) l(s, t, id) where not exists (select 1 from dropped where dropped.id = l.id);
                    else
                      insert into {{prefix}}_loose (scope, term, id) select l.s, l.t, l.id from unnest(v_ls, v_lt, v_lid) l(s, t, id);
                    end if;
                  end if;
                end if;
                -- A few loose copies judged again, by a read committed write only: reading the list from a snapshot that can't
                -- see what was added since could drop a copy in use.
                if pg_catalog.current_setting('transaction_isolation') = 'read committed' then
                  perform {{prefix}}_tidy(4, null);
                end if;
              end $sync$;
            -- Up to p_limit loose entries judged again (those least lately tried first, and, where p_before is given, only those
            -- noted and tried before it, so a pass ends), none waited on: an entry or a copy another holds is skipped. An entry leaves the list only if this
            -- read it, and only if its copy is gone, or in use (a posting of it live that nobody is deleting), or dropped here (held,
            -- and no posting names it). The rest are marked tried. How many it read. It takes no lock on a posting.
            create or replace function {{prefix}}_tidy(p_limit integer, p_before timestamptz) returns integer language plpgsql set search_path = {{schema}}, pg_temp
              as $tidy$
              declare v_c tid[]; v_s text[]; v_t text[]; v_id bigint[]; v_held bigint[]; v_done tid[] := '{}'; v_i integer;
              begin
                -- Every write of the table holds it first, and so does this: a truncate of it waits for either, never the reverse.
                execute 'lock table @@relation@@ in access share mode';
                select coalesce(array_agg(o.ctid), '{}'), coalesce(array_agg(o.scope), '{}'), coalesce(array_agg(o.term), '{}'), coalesce(array_agg(o.id), '{}')
                  into v_c, v_s, v_t, v_id
                  from (select o.ctid, o.scope, o.term, o.id from {{prefix}}_loose o
                        where p_before is null or (o.noted < p_before and (o.tried is null or o.tried < p_before))
                        order by o.tried nulls first limit p_limit for update skip locked) o;
                if pg_catalog.cardinality(v_c) = 0 then return 0; end if;
                -- Each copy looked up by its whole key, so even a plan cached while the table was small reads it by its index.
                select coalesce(array_agg(h.id), '{}') into v_held from (
                  select l.s, l.t, l.id from unnest(v_s, v_t, v_id) l(s, t, id) order by l.s collate "C", l.t collate "C", l.id) l
                  cross join lateral (select d.id from {{prefix}}_words d where d.scope = l.s and d.term = l.t and d.id = l.id for update of d skip locked) h;
                for v_i in 1 .. pg_catalog.cardinality(v_c) loop
                  if not exists (select 1 from {{prefix}}_words d where d.scope = v_s[v_i] and d.term = v_t[v_i] and d.id = v_id[v_i]) then
                    v_done := v_done || v_c[v_i];
                    continue;
                  end if;
                  if exists (select 1 from {{prefix}}_terms p where p.scope = v_s[v_i] and p.term = v_t[v_i] and p.word = v_id[v_i]
                               and {{schema}}.levee_search_live(p.xmax)) then
                    v_done := v_done || v_c[v_i];
                  elsif v_id[v_i] = any (v_held)
                        and not exists (select 1 from {{prefix}}_terms p where p.scope = v_s[v_i] and p.term = v_t[v_i] and p.word = v_id[v_i]) then
                    delete from {{prefix}}_words d where d.scope = v_s[v_i] and d.term = v_t[v_i] and d.id = v_id[v_i];
                    v_done := v_done || v_c[v_i];
                  end if;
                end loop;
                delete from {{prefix}}_loose o where o.ctid = any (v_done);
                update {{prefix}}_loose o set tried = pg_catalog.clock_timestamp() where o.ctid = any (v_c) and not o.ctid = any (v_done);
                return pg_catalog.cardinality(v_c);
              end $tidy$;

            create or replace function {{prefix}}_sync(p_keys @@type@@[]) returns void language plpgsql set search_path = {{schema}}, pg_temp
              as $sync$
              declare v_was text[] := {{schema}}.levee_search_widen();
              begin
                perform {{prefix}}_rows(p_keys);
                perform {{schema}}.levee_search_narrow(v_was);
              end $sync$;

            create or replace function {{prefix}}_insert() returns trigger language plpgsql security definer set search_path = {{schema}}, pg_temp
              as $t$ begin perform {{prefix}}_sync(array(select x.@@key@@ from new_rows x)); return null; end $t$;
            create or replace function {{prefix}}_update() returns trigger language plpgsql security definer set search_path = {{schema}}, pg_temp
              as $t$ begin
                perform {{prefix}}_sync(array(
                  select o.k from (select x.@@key@@ as k, @@compared@@ from old_rows x except select x.@@key@@, @@compared@@ from new_rows x) o
                  union
                  select n.k from (select x.@@key@@ as k, @@compared@@ from new_rows x except select x.@@key@@, @@compared@@ from old_rows x) n));
                return null; end $t$;
            create or replace function {{prefix}}_delete() returns trigger language plpgsql security definer set search_path = {{schema}}, pg_temp
              as $t$ begin perform {{prefix}}_sync(array(select x.@@key@@ from old_rows x)); return null; end $t$;
            create or replace function {{prefix}}_truncate() returns trigger language plpgsql security definer set search_path = {{schema}}, pg_temp
              as $t$ begin truncate {{prefix}}_words, {{prefix}}_terms, {{prefix}}_keys, {{prefix}}_loose; return null; end $t$;
            -- Its rows, seen as the platform sees them, so a fill and its threshold count every scope's.
            create or replace function {{prefix}}_count() returns bigint language plpgsql set search_path = {{schema}}, pg_temp
              as $c$
              declare v_was text[] := {{schema}}.levee_search_widen(); v_rows bigint;
              begin
                select count(*) into v_rows from (select 1 from @@relation@@ limit {{SearchFillInPlace + 1}}) x;
                perform {{schema}}.levee_search_narrow(v_was);
                return v_rows;
              end $c$;

            -- One batch of the fill: the next keys past its cursor, each row held for share so a write waits for the batch and then
            -- writes its own, rewritten from what's there now. A row an open transaction holds is passed over, never waited on,
            -- kept in the registry and tried again once the pass reaches the end, with the rest. True once ready (kept reads moved
            -- on), false with more to do, null when only rows still held are left.
            create or replace function {{prefix}}_fill() returns boolean language plpgsql set search_path = {{schema}}, pg_temp
              as $fill$
              declare v_was text[] := {{schema}}.levee_search_widen(); v_done boolean;
              begin
                v_done := {{prefix}}_batch();
                perform {{schema}}.levee_search_narrow(v_was);
                return v_done;
              end $fill$;
            create or replace function {{prefix}}_batch() returns boolean language plpgsql set search_path = {{schema}}, pg_temp
              as $fill$
              declare v_state text; v_cursor text; v_passed text[]; v_swept boolean; v_room integer; v_next @@type@@[] := '{}';
                v_keys @@type@@[]; v_got @@type@@[]; v_analyzed boolean; v_whole boolean;
              begin
                select i.state, i.cursor, i.passed, i.swept, i.analyzed into v_state, v_cursor, v_passed, v_swept, v_analyzed
                  from {{schema}}.{{SearchIndexTable}} i where i.id = @@id@@ for update;
                if not found or v_state = 'ready' then return true; end if;
                v_whole := v_swept and pg_catalog.cardinality(v_passed) = 0;
                if not {{schema}}.levee_platform() then
                  raise exception 'Levee''s search fill can''t see every scope''s rows of %', '@@relation@@';
                end if;
                -- At most a thousand passed over at once: the pass reads only as far as there's room, and no further until some are
                -- let go. Once it has reached the end, every row past it was written since by a trigger, which kept it.
                v_room := 1000 - pg_catalog.cardinality(v_passed);
                if not v_swept and v_room > 0 then
                  select coalesce(array_agg(x.k order by x.k), '{}') into v_next from (
                    select r.@@key@@ as k from @@relation@@ r where v_cursor is null or r.@@key@@ > v_cursor::@@type@@@@keycoll@@ order by r.@@key@@ limit v_room) x;
                  v_swept := pg_catalog.cardinality(v_next) < v_room;
                end if;
                -- Those passed over are tried again once the pass has reached the end, or once there's no room to pass more.
                v_keys := v_next || case when v_swept or v_room <= 0 then array(select p::@@type@@ from unnest(v_passed) p) else '{}' end;
                select coalesce(array_agg(x.k order by x.k), '{}') into v_got from (
                  select r.@@key@@ as k from @@relation@@ r where r.@@key@@ = any (v_keys@@keycoll@@) order by r.@@key@@ for share skip locked) x;
                perform {{prefix}}_rows(v_got);
                -- Still passed over: each key tried here and not held whose row is still there (one deleted since needs nothing),
                -- and those passed over before that weren't tried.
                v_passed := array(select distinct u.k::text from unnest(v_keys) u(k)
                                  where not u.k = any (v_got@@keycoll@@) and exists (select 1 from @@relation@@ r where r.@@key@@ = u.k@@keycoll@@))
                  || case when v_swept or v_room <= 0 then '{}' else v_passed end;
                update {{schema}}.{{SearchIndexTable}} set passed = v_passed, swept = v_swept,
                    cursor = coalesce(v_next[pg_catalog.cardinality(v_next)]::text, cursor)
                  where id = @@id@@;
                if not v_swept or pg_catalog.cardinality(v_passed) > 0 then
                  return case when pg_catalog.cardinality(v_got) = 0 then null else false end;
                end if;
                -- The cutover drops the old generation's triggers, which locks the table: done in a batch holding no row, and only
                -- if the table's lock is free now, so no write waiting on this batch is waited on by it as well.
                if pg_catalog.cardinality(v_got) > 0 then return false; end if;
                -- Analyzed whole before it answers, so no write goes on planning for the tables it began as: by its caller after
                -- the batch that found it whole, holding nothing this does; here only where a batch that began whole finds it
                -- still not (the caller missed a lock, or an earlier build's fill is calling).
                if not v_analyzed then
                  if not v_whole then return false; end if;
                  if not {{schema}}.levee_search_analyze(@@id@@) then return null; end if;
                end if;
                if exists (select 1 from {{schema}}.{{SearchIndexTable}} i
                           where i.relation = (select o.relation from {{schema}}.{{SearchIndexTable}} o where o.id = @@id@@) and i.id <> @@id@@) then
                  begin
                    execute 'lock table @@relation@@ in access exclusive mode nowait';
                  exception when lock_not_available then
                    return null;
                  end;
                end if;
                -- The generation it replaces answered until now: dropped as this one takes its place, in this commit.
                perform {{schema}}.levee_search_drop(i.id) from {{schema}}.{{SearchIndexTable}} i
                  where i.relation = (select o.relation from {{schema}}.{{SearchIndexTable}} o where o.id = @@id@@) and i.id <> @@id@@;
                update {{schema}}.{{SearchIndexTable}} set state = 'ready', cursor = null, swept = false where id = @@id@@;
                if to_regprocedure('{{schema}}.levee_read_generation_count(text)') is not null then
                  perform {{schema}}.levee_read_generation_count('');
                end if;
                return true;
              end $fill$;

            -- A search's candidates in a scope (or, for the platform, every scope): words matched exactly, as the last word's
            -- prefix, inside a word, or within the allowance; identifiers whole; then ranked, capped and re-read.
            -- An earlier build's, which took no strictness and no addresses among the words.
            drop function if exists {{prefix}}_find(boolean, text, text[], text, text, text, integer);
            create or replace function {{prefix}}_find(p_all boolean, p_scope text, p_tokens text[], p_emails text[], p_email text, p_code text, p_phone text,
                p_limit integer, p_typos text)
              returns table(key @@type@@, rank integer, more boolean) language plpgsql stable
              -- A search reads a few pages: compiling its plan, which a broad estimate of every split and join makes look
              -- dear enough to compile, would cost more than running it.
              set jit = off
              as $find$
              begin
                if p_all then
                @@find_all@@
                else
                @@find_scope@@
                end if;
              end $find$;

            revoke all on function {{prefix}}_rows(@@type@@[]), {{prefix}}_tidy(integer, timestamptz), {{prefix}}_sync(@@type@@[]), {{prefix}}_batch(), {{prefix}}_insert(), {{prefix}}_update(), {{prefix}}_delete(), {{prefix}}_truncate(),
              {{prefix}}_count(), {{prefix}}_fill(), {{prefix}}_find(boolean, text, text[], text[], text, text, text, integer, text) from public;$template$,
              '@@find_all@@', replace(replace(v_find, '@@d@@', 'true'), '@@k@@', 'true')),
              '@@find_scope@@', replace(replace(v_find, '@@d@@', 'd.scope = p_scope'), '@@k@@', 'k.scope = p_scope')),
              '@@words_of@@', v_words), '@@identifiers_of@@', v_identifiers), '@@compared@@', v_compared),
              '@@key@@', quote_ident(g.key_column));
            execute replace(replace(replace(replace(replace(v_code, '@@scope@@', quote_ident(g.scope_column)), '@@relation@@', g.relation::regclass::text),
              '@@type@@', g.key_type), '@@id@@', p_id::text), '@@keycoll@@', g.key_collation);
          end $code$;

        -- Whether a generation's tables are this release's: its words in copies, each posting naming its copy, and its loose copies
        -- recorded. One made before can't be kept by this code, so it's dropped (and replaced as its table's declaration is replayed).
        create or replace function {{schema}}.levee_search_shaped(p_id integer) returns boolean language sql stable set search_path = {{schema}}, pg_temp
          as $shaped$ select exists (select 1 from pg_catalog.pg_attribute a
                                    where a.attrelid = pg_catalog.to_regclass('{{schema}}.levee_search_' || p_id || '_loose') and a.attname = 'tried' and not a.attisdropped)
                        and exists (select 1 from pg_catalog.pg_attribute a
                                    where a.attrelid = pg_catalog.to_regclass('{{schema}}.levee_search_' || p_id || '_terms') and a.attname = 'word' and not a.attisdropped) $shaped$;

        -- A generation's tables, its code and the triggers that keep it.
        create or replace function {{schema}}.levee_search_make(p_id integer) returns void language plpgsql set search_path = {{schema}}, pg_temp
          as $make$
          declare g record;
          begin
            select i.* into g from {{schema}}.{{SearchIndexTable}} i where i.id = p_id;
            execute replace(replace($tables$
              create table {{prefix}}_words (scope text collate "C" not null, term text collate "C" not null, id bigint generated always as identity,
                primary key (scope, term, id));
              create table {{prefix}}_terms (scope text collate "C" not null, term text collate "C" not null, field smallint not null, key @@keydecl@@ not null,
                word bigint not null, primary key (scope, term, field, key),
                constraint levee_search_@@id@@_terms_word foreign key (scope, term, word) references {{prefix}}_words (scope, term, id));
              create index levee_search_@@id@@_terms_key on {{prefix}}_terms (key);
              create table {{prefix}}_keys (scope text collate "C" not null, field smallint not null, value text collate "C" not null, key @@keydecl@@ not null,
                primary key (scope, field, value, key));
              create index levee_search_@@id@@_keys_key on {{prefix}}_keys (key);
              -- Copies left with no posting a write could judge without waiting: recorded, never unique, so writers never meet
              -- here, and dropped by later writes, or by the Tool's fill, that can judge them without waiting.
              create table {{prefix}}_loose (scope text collate "C" not null, term text collate "C" not null, id bigint not null,
                noted timestamptz not null default pg_catalog.clock_timestamp(), tried timestamptz);
              create index levee_search_@@id@@_loose_tried on {{prefix}}_loose (tried nulls first);
              revoke all on table {{prefix}}_words, {{prefix}}_terms, {{prefix}}_keys, {{prefix}}_loose from public;
              $tables$, '@@keydecl@@', g.key_declared), '@@id@@', p_id::text);
            perform {{schema}}.levee_search_code(p_id);
            execute replace(replace($triggers$
            create trigger levee_search_@@id@@_insert after insert on @@relation@@ referencing new table as new_rows
              for each statement execute function {{prefix}}_insert();
            create trigger levee_search_@@id@@_update after update on @@relation@@ referencing old table as old_rows new table as new_rows
              for each statement execute function {{prefix}}_update();
            create trigger levee_search_@@id@@_delete after delete on @@relation@@ referencing old table as old_rows
              for each statement execute function {{prefix}}_delete();
            create trigger levee_search_@@id@@_truncate after truncate on @@relation@@
              for each statement execute function {{prefix}}_truncate();
              $triggers$, '@@relation@@', g.relation::regclass::text), '@@id@@', p_id::text);
          end $make$;

        -- A table's search, as its declaration has it: refused unless the table is one scope's alone; where the generation there
        -- stores what this one would, under the same isolation, its code and its strictness brought up to this release in place;
        -- otherwise a new generation, filling, beside the one it replaces, which answers, kept by its own triggers, until the new
        -- one is ready, filled here when the table is small.
        create or replace function {{schema}}.levee_search_install(p_table regclass, p_definition text, p_key text, p_typos text,
            p_numbers smallint[], p_kinds text[], p_columns text[], p_probe text) returns void language plpgsql set search_path = {{schema}}, pg_temp
          as $install$
          declare v_kind char; v_scope text; v_policy oid; v_others integer; v_same boolean; v_type text; v_collation text; v_declared text; v_isolation text;
            g record; v_id integer; v_typos_was text;
          begin
            -- One installer of a table's search at a time: the second sees what the first left.
            perform pg_catalog.pg_advisory_xact_lock(pg_catalog.hashtextextended('levee_search', p_table::oid::bigint));
            select c.relkind into v_kind from pg_catalog.pg_class c where c.oid = p_table;
            if v_kind <> 'r' or exists (select 1 from pg_catalog.pg_inherits i where i.inhrelid = p_table or i.inhparent = p_table) then
              raise exception '% is partitioned or inherited, which Levee''s search doesn''t hold', p_table
                using hint = 'Fix: search an ordinary table, one scope''s (EnableScopeIsolation).';
            end if;
            select p.oid into v_policy from pg_catalog.pg_policy p where p.polrelid = p_table and p.polname = 'levee_scope';
            select count(*) into v_others from pg_catalog.pg_policy p where p.polrelid = p_table and p.polname <> 'levee_scope';
            select a.attname into v_scope from pg_catalog.pg_depend d
              join pg_catalog.pg_attribute a on a.attrelid = d.refobjid and a.attnum = d.refobjsubid
              where d.classid = 'pg_catalog.pg_policy'::regclass and d.objid = v_policy and d.refclassid = 'pg_catalog.pg_class'::regclass and d.refobjsubid > 0;
            -- No policy at all: most often a table made in the same migration, its isolation not yet written above the search.
            if v_policy is null and v_others = 0 then
              raise exception '% has no isolation, and Levee''s search installs only on a table one scope''s alone: its isolation goes above EnableDeclaredSearch(TargetModel) in the migration', p_table
                using hint = format('Fix: above migrationBuilder.EnableDeclaredSearch(TargetModel), migrationBuilder.EnableDeclaredIsolation(TargetModel) where its mapping declares HasScopeIsolation, or migrationBuilder.EnableScopeIsolation("%s", "<YourScopeColumn>").', p_table::text);
            end if;
            if v_policy is null or v_others > 0 or v_scope is null
               or not (select c.relrowsecurity and c.relforcerowsecurity from pg_catalog.pg_class c where c.oid = p_table) then
              raise exception '% isn''t one scope''s alone, which is the only isolation Levee''s search holds yet', p_table
                using hint = 'Fix: EnableScopeIsolation (HasScopeIsolation) on it, with no other policy (a holder''s, a partition''s, a parent''s, a shared or platform-only table''s isn''t searched yet).';
            end if;
            -- Exactly Isolation's policy on that column, proven by its own text made beside it and compared as Postgres prints both.
            execute format('create policy levee_search_probe on %s using (%s) with check (%s)', p_table,
              replace(p_probe, '@@scope@@', quote_ident(v_scope)), replace(p_probe, '@@scope@@', quote_ident(v_scope)));
            select a.polcmd = b.polcmd and a.polpermissive = b.polpermissive and a.polroles = b.polroles
                   and pg_catalog.pg_get_expr(a.polqual, a.polrelid) = pg_catalog.pg_get_expr(b.polqual, b.polrelid)
                   and pg_catalog.pg_get_expr(a.polwithcheck, a.polrelid) = pg_catalog.pg_get_expr(b.polwithcheck, b.polrelid)
              into v_same from pg_catalog.pg_policy a, pg_catalog.pg_policy b
              where a.oid = v_policy and b.polrelid = p_table and b.polname = 'levee_search_probe';
            execute format('drop policy levee_search_probe on %s', p_table);
            if not v_same then
              raise exception '%''s levee_scope policy isn''t the one EnableScopeIsolation writes, so its search can''t say what a scope may read', p_table
                using hint = 'Fix: EnableScopeIsolation (HasScopeIsolation) on it again, in a migration before this one.';
            end if;
            select pg_catalog.format_type(a.atttypid, a.atttypmod), coalesce(' collate ' || pg_catalog.quote_ident(cn.nspname) || '.' || pg_catalog.quote_ident(co.collname), '')
              into v_type, v_collation from pg_catalog.pg_attribute a
              left join pg_catalog.pg_collation co on co.oid = a.attcollation and a.attcollation <> 0
              left join pg_catalog.pg_namespace cn on cn.oid = co.collnamespace
              where a.attrelid = p_table and a.attname = p_key and not a.attisdropped;
            v_declared := v_type || v_collation;
            if not {{schema}}.levee_search_keyed(p_table, p_key) then
              raise exception '%''s key % isn''t unique and checked at once, which Levee''s search needs to keep its words', p_table, p_key
                using hint = 'Fix: a primary key (or unique constraint) on it that isn''t deferrable, as EF Core makes one.';
            end if;
            v_isolation := {{schema}}.levee_search_isolation(p_table);
            -- A generation answers only while it's kept: every one that can't go on being kept (a trigger missing or changed, so
            -- writes were missed; the isolation, the key or the scope column not what it was made under; a column it reads gone,
            -- or made another kind of type, its rows rewritten with no trigger) is dropped first, whichever it is.
            for g in select i.* from {{schema}}.{{SearchIndexTable}} i where i.relation = p_table::oid loop
              if g.isolation <> v_isolation or g.key_column <> p_key or g.key_declared <> v_declared or g.scope_column <> v_scope
                 or exists (select 1 from {{schema}}.levee_search_unheld(g.id)) or not {{schema}}.levee_search_shaped(g.id)
                 or exists (select 1 from unnest(g.columns || g.key_column || g.scope_column) c
                            where not exists (select 1 from pg_catalog.pg_attribute a where a.attrelid = p_table and a.attname = c and not a.attisdropped))
                 or {{schema}}.levee_search_typed(g.id) is distinct from {{schema}}.levee_search_types(p_table, g.columns) then
                perform {{schema}}.levee_search_drop(g.id);
              end if;
            end loop;
            select i.* into g from {{schema}}.{{SearchIndexTable}} i where i.relation = p_table::oid order by i.id desc limit 1;
            v_typos_was := case when found then g.typos end;
            if found and g.numbers = p_numbers and g.kinds = p_kinds and g.columns = p_columns and g.folding is not distinct from {{schema}}.levee_search_folding() then
              update {{schema}}.{{SearchIndexTable}} set definition = p_definition, typos = p_typos, types = coalesce(types, {{schema}}.levee_search_types(p_table, columns))
                where id = g.id and (definition is distinct from p_definition or typos is distinct from p_typos or types is null);
              -- Its strictness is read from here as each search runs: a kept read answered under the old one would go on showing it.
              if v_typos_was is distinct from p_typos and to_regprocedure('{{schema}}.levee_read_generation_count(text)') is not null then
                perform {{schema}}.levee_read_generation_count('');
              end if;
              perform {{schema}}.levee_search_code(i.id) from {{schema}}.{{SearchIndexTable}} i where i.relation = p_table::oid;
              -- One an earlier build filled was never analyzed; one this can't analyze now is left to the next fill.
              perform {{schema}}.levee_search_analyze(i.id) from {{schema}}.{{SearchIndexTable}} i where i.relation = p_table::oid and i.state = 'ready';
              return;
            end if;
            -- What's left still kept answers, and is kept, until its replacement is ready; a fill under way for what's replaced
            -- is replaced with it.
            perform {{schema}}.levee_search_drop(i.id) from {{schema}}.{{SearchIndexTable}} i where i.relation = p_table::oid and i.state = 'filling';
            insert into {{schema}}.{{SearchIndexTable}} (relation, definition, isolation, state, key_column, key_type, key_declared, key_collation, scope_column, typos, numbers, kinds, columns, folding, types)
              values (p_table::oid, p_definition, v_isolation, 'filling', p_key, v_type, v_declared, v_collation, v_scope, p_typos, p_numbers, p_kinds, p_columns, {{schema}}.levee_search_folding(),
                      {{schema}}.levee_search_types(p_table, p_columns))
              returning id into v_id;
            -- The new declaration's strictness holds from now, while the generation it replaces answers until this one is ready.
            if v_typos_was is distinct from p_typos and v_typos_was is not null and to_regprocedure('{{schema}}.levee_read_generation_count(text)') is not null then
              perform {{schema}}.levee_read_generation_count('');
            end if;
            perform {{schema}}.levee_search_start(v_id);
          end $install$;

        -- Whether a table's statistics no longer describe it: none (never analyzed, or only vacuumed), or its pages grown past
        -- p_growth times those its last analyze or vacuum counted.
        create or replace function {{schema}}.levee_search_stale(p_table regclass, p_growth float8) returns boolean language sql stable
          set search_path = {{schema}}, pg_temp
          as $stale$ select c.reltuples < 0
                        or not exists (select 1 from pg_catalog.pg_stats s where s.schemaname = n.nspname and s.tablename = c.relname)
                        or pg_catalog.pg_relation_size(c.oid) / pg_catalog.current_setting('block_size')::bigint > p_growth * greatest(c.relpages, 1)
                      from pg_catalog.pg_class c join pg_catalog.pg_namespace n on n.oid = c.relnamespace where c.oid = p_table $stale$;

        -- A generation's tables of words analyzed where their statistics no longer describe them: while it fills, each time one
        -- has doubled; once it's filled, each holding a row, before it may answer (recorded, so its cutover tried again doesn't
        -- analyze again); once ready, any grown a tenth past them (one an earlier build filled, or written from empty). The new
        -- statistics invalidate plans every session made for them smaller. A table holding no row, or under ten pages, is left
        -- never analyzed: the planner takes it for ten pages, where analyzed it would plan scans for what it holds now, and keep
        -- them cached as it's written from small. The searched table
        -- is locked first, as its writes and a truncate take it, and nothing is waited on past a moment: false where autovacuum,
        -- another analyze or a truncate holds a table, to try again later. Its locks let every write by.
        create or replace function {{schema}}.levee_search_analyze(p_id integer) returns boolean language plpgsql
          set search_path = {{schema}}, pg_temp set lock_timeout = '100ms'
          as $analyze$
          declare g record; v_whole boolean; v_table regclass; v_rows boolean; v_targets text[] := '{}'; v_name text;
          begin
            begin
              select i.relation, i.state, i.swept, i.passed, i.analyzed into g from {{schema}}.{{SearchIndexTable}} i where i.id = p_id;
              if not found or not exists (select 1 from pg_catalog.pg_class c where c.oid = g.relation) then return true; end if;
              v_whole := g.state = 'filling' and g.swept and pg_catalog.cardinality(g.passed) = 0 and not g.analyzed;
              execute format('lock table %s in access share mode', g.relation::regclass);
              foreach v_name in array array['keys', 'terms', 'words', 'loose'] loop
                v_table := pg_catalog.to_regclass('{{schema}}.levee_search_' || p_id || '_' || v_name);
                continue when v_table is null;
                execute format('select exists (select 1 from %s)', v_table) into v_rows;
                if v_rows and pg_catalog.pg_relation_size(v_table) >= 10 * pg_catalog.current_setting('block_size')::bigint and (v_whole or {{schema}}.levee_search_stale(v_table, case when g.state = 'ready' then 1.1 else 2 end)) then
                  if not pg_catalog.pg_has_role((select c.relowner from pg_catalog.pg_class c where c.oid = v_table), 'usage') then
                    raise exception '% can''t analyze %, which Levee''s search keeps its words in', current_user, v_table
                      using hint = 'Fix: run the migrations and FillSearch as the role that owns Levee''s tables.';
                  end if;
                  v_targets := v_targets || v_table::text;
                end if;
              end loop;
              if pg_catalog.cardinality(v_targets) > 0 then
                execute 'lock table ' || pg_catalog.array_to_string(v_targets, ', ') || ' in share update exclusive mode nowait';
                execute 'analyze ' || pg_catalog.array_to_string(v_targets, ', ');
              end if;
              if v_whole then
                update {{schema}}.{{SearchIndexTable}} set analyzed = true where id = p_id;
              end if;
            exception when lock_not_available then
              return false;
            end;
            return true;
          end $analyze$;

        -- A generation just registered: made, and filled here when its table is small.
        create or replace function {{schema}}.levee_search_start(p_id integer) returns void language plpgsql set search_path = {{schema}}, pg_temp
          as $start$
          declare v_rows bigint; v_done boolean;
          begin
            perform {{schema}}.levee_search_make(p_id);
            execute format('select {{schema}}.%I()', 'levee_search_' || p_id || '_count') into v_rows;
            if v_rows <= {{SearchFillInPlace}} then
              loop
                execute format('select {{schema}}.%I()', 'levee_search_' || p_id || '_fill') into v_done;
                exit when v_done;
                if not v_done and not {{schema}}.levee_search_analyze(p_id) then v_done := null; end if;
                if v_done is null then perform pg_catalog.pg_sleep(0.02); end if;
              end loop;
            end if;
          end $start$;

        -- What isn't whole of a generation's triggers: each on, after each statement of its event, Levee's function, the
        -- transition tables it reads, and no condition, column list or argument that would let a write past it.
        create or replace function {{schema}}.levee_search_unheld(p_id integer) returns setof text language plpgsql stable
          set search_path = {{schema}}, pg_temp
          as $unheld$
          declare v_relation oid; v_op text; v_type integer; v_old text; v_new text;
          begin
            select i.relation into v_relation from {{schema}}.{{SearchIndexTable}} i where i.id = p_id;
            foreach v_op in array array['insert', 'update', 'delete', 'truncate'] loop
              v_type := case v_op when 'insert' then 4 when 'update' then 16 when 'delete' then 8 else 32 end;
              v_old := case when v_op in ('update', 'delete') then 'old_rows' end;
              v_new := case when v_op in ('insert', 'update') then 'new_rows' end;
              if not exists (select 1 from pg_catalog.pg_trigger t
                             where t.tgrelid = v_relation and t.tgname = 'levee_search_' || p_id || '_' || v_op
                               and t.tgenabled in ('O', 'A') and t.tgtype = v_type and not t.tgisinternal and t.tgconstraint = 0
                               and t.tgfoid = coalesce(to_regprocedure('{{schema}}.levee_search_' || p_id || '_' || v_op || '()'), 0)
                               and t.tgqual is null and t.tgattr::text = '' and t.tgnargs = 0
                               and t.tgoldtable::text is not distinct from v_old and t.tgnewtable::text is not distinct from v_new) then
                return next 'no levee_search_' || p_id || '_' || v_op || ' trigger after each ' || v_op || ' statement';
              end if;
            end loop;
          end $unheld$;

        -- Every generation brought up to this release in place: its code written again, its words and its fill's progress left as
        -- they are, so it's safe to run again. A generation of a table gone is dropped. A table whose newest generation was folded
        -- under another version of Levee's collation gets a new one beside it, the old one answering until it's ready.
        create or replace function {{schema}}.levee_search_upgrade() returns void language plpgsql set search_path = {{schema}}, pg_temp
          as $upgrade$
          declare g record; v_id integer;
          begin
            for g in select i.* from {{schema}}.{{SearchIndexTable}} i order by i.id loop
              if exists (select 1 from pg_catalog.pg_class c where c.oid = g.relation) and {{schema}}.levee_search_shaped(g.id) then
                perform {{schema}}.levee_search_code(g.id);
                if g.state = 'ready' then
                  perform {{schema}}.levee_search_analyze(g.id);
                end if;
              else
                perform {{schema}}.levee_search_drop(g.id);
              end if;
            end loop;
            for g in select distinct on (i.relation) i.* from {{schema}}.{{SearchIndexTable}} i order by i.relation, i.id desc loop
              if g.folding is distinct from {{schema}}.levee_search_folding() then
                perform pg_catalog.pg_advisory_xact_lock(pg_catalog.hashtextextended('levee_search', g.relation::bigint));
                perform {{schema}}.levee_search_drop(i.id) from {{schema}}.{{SearchIndexTable}} i where i.relation = g.relation and i.state = 'filling';
                insert into {{schema}}.{{SearchIndexTable}} (relation, definition, isolation, state, key_column, key_type, key_declared, key_collation, scope_column, typos, numbers, kinds, columns, folding, types)
                  values (g.relation, g.definition, g.isolation, 'filling', g.key_column, g.key_type, g.key_declared, g.key_collation, g.scope_column, g.typos, g.numbers, g.kinds, g.columns, {{schema}}.levee_search_folding(),
                          {{schema}}.levee_search_types(g.relation, g.columns))
                  returning id into v_id;
                perform {{schema}}.levee_search_start(v_id);
              end if;
            end loop;
          end $upgrade$;
        revoke all on function {{schema}}.levee_search_code(integer), {{schema}}.levee_search_shaped(integer), {{schema}}.levee_search_make(integer), {{schema}}.levee_search_unheld(integer),
          {{schema}}.levee_search_install(regclass, text, text, text, smallint[], text[], text[], text), {{schema}}.levee_search_start(integer), {{schema}}.levee_search_upgrade(),
          {{schema}}.levee_search_stale(regclass, float8), {{schema}}.levee_search_analyze(integer) from public;
        """;
    }
}
