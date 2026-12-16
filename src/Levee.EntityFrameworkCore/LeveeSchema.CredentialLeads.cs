using System.Globalization;

namespace Levee.EntityFrameworkCore;

public static partial class LeveeSchema
{
    /// <summary>The leads of the credentials the app hands out (<see cref="Levee.CredentialLeads"/>), as the owner wrote them.</summary>
    internal const string CredentialLeadTable = "levee_credential_lead";

    /// <summary>
    /// The transaction advisory lock, one for the database, that the owner's write of any schema's leads and an adoption each take
    /// before they look: a schema whose leads table isn't committed yet is one neither could lock or see.
    /// </summary>
    internal const string CredentialLeadsLock = "pg_advisory_xact_lock(hashtextextended('levee_credential_leads', 0))";

    /// <summary>
    /// <see cref="CredentialLeadsLock"/> as a statement of a migration's: in a DO block, since EF's idempotent script runs each
    /// migration's SQL inside PL/pgSQL, where a bare select has nowhere to put its row.
    /// </summary>
    internal const string TakeCredentialLeadsLock = $"do $levee$ begin perform {CredentialLeadsLock}; end $levee$;";

    /// <summary>
    /// The app's credential leads (0.15.0): a row per lead, its kind's and whether credentials are issued under it, written by the
    /// owner alone (<see cref="CredentialLeads(Levee.CredentialLeads, string)"/>) and empty until then. A write registers a client only
    /// under its kind's issued lead, and the owner adopts no id starting with any; the runtime role reads them through
    /// <c>levee_credential_leads()</c>, which a Host's start compares with its own.
    /// </summary>
    private static string CredentialLeadsTable(string schema) => $$"""
            create table if not exists {{schema}}.{{CredentialLeadTable}} (
              lead text primary key check (lead ~ '{{Levee.CredentialLeads.SqlPattern}}'),
              kind text not null check (kind in ('{{Levee.CredentialLeads.ApiKey}}', '{{Levee.CredentialLeads.RegisteredClient}}', '{{Levee.CredentialLeads.ThirdPartyClient}}')),
              issued boolean not null
            );
            create unique index if not exists {{CredentialLeadTable}}_issued on {{schema}}.{{CredentialLeadTable}} (kind) where issued;
            revoke all on table {{schema}}.{{CredentialLeadTable}} from public;
            create or replace function {{schema}}.levee_credential_leads() returns table (kind text, lead text, issued boolean)
              language sql stable security definer
              set search_path = {{schema}}, pg_temp
              as $$ select l.kind, l.lead, l.issued from {{schema}}.{{CredentialLeadTable}} l order by l.kind, l.lead $$;
            revoke all on function {{schema}}.levee_credential_leads() from public;
            -- Each lead a credential still read was made under, its kind's, that the table doesn't list: every client Levee made (revoked
            -- too), every live key; what the owner's write refuses to drop, and what a Host's start refuses to find.
            -- plpgsql, whose body is read as it runs: the registered clients' table is made after this.
            create or replace function {{schema}}.levee_credential_leads_unlisted() returns table (kind text, lead text)
              language plpgsql stable security definer
              set search_path = {{schema}}, pg_temp
              as $$
              begin
                return query select distinct h.kind, h.lead from (
                    select '{{Levee.CredentialLeads.RegisteredClient}}'::text as kind, left(c.client_id, length(c.client_id) - {{ApiKeyText.PrefixLength}}) as lead
                      from {{schema}}.{{RegisteredClientTable}} c where not c.adopted
                    union all
                    select '{{Levee.CredentialLeads.ApiKey}}'::text, k.lead from {{schema}}.{{ApiKeyTable}} k
                      where k.revoked_at is null and (k.expires_at is null or k.expires_at > now())) h
                  where not exists (select from {{schema}}.{{CredentialLeadTable}} l where l.kind = h.kind and l.lead = h.lead)
                  order by 1, 2;
              end $$;
            revoke all on function {{schema}}.levee_credential_leads_unlisted() from public;
            do $levee$
            begin
              if to_regprocedure('{{schema}}.levee_runtime()') is not null then
                execute format('grant execute on function {{string.Join(", ", CredentialLeadFunctions(schema))}} to %I', {{schema}}.levee_runtime());
              end if;
            end $levee$;
            """;

    /// <summary>The functions the runtime role reads the app's credential leads through.</summary>
    internal static string[] CredentialLeadFunctions(string schema) => [$"{schema}.levee_credential_leads()", $"{schema}.levee_credential_leads_unlisted()"];

    /// <summary>
    /// Writes <paramref name="leads"/> as the app's credential leads, in place of what was there: run by the schema's owner after
    /// <see cref="Modules"/> installs API access (<c>Levee.ApiAccess</c>), by a Tool from the one declaration the Host composes with
    /// (<c>o.CredentialLeads(...)</c>), or in a migration (<c>migrationBuilder.Sql(LeveeSchema.CredentialLeads(...))</c>, the leads
    /// written there as literals); the Host doesn't start where they differ. Where API access isn't installed at this release's
    /// version, it's installed first, as <see cref="Modules"/> would, so a migration from before the module keeps working; one
    /// installed by a newer release is refused before anything changes. On a schema from before 0.17.0, which records no modules
    /// (a migration of then, pending when the packages moved, runs before the upgrade's), the leads are written as that release
    /// wrote them, and the modules' step after the upgrade installs API access over them. Refused, in a transaction at read committed, while a client
    /// Levee made is under a registered client's lead these drop, or a live key under a key's (keep it in
    /// <see cref="CredentialLead.Retired"/>), or an adopted client's id, in any schema of the database, starts with one of them.
    /// One statement, safe to run again.
    /// </summary>
    public static string CredentialLeads(Levee.CredentialLeads leads, string schema = "public")
    {
        ArgumentNullException.ThrowIfNull(leads);
        Identifier(schema, nameof(schema));
        if (leads.Problem() is { } problem)
        {
            throw new ArgumentException(problem, nameof(leads));
        }
        // Each lead is a-z, 0-9 and '_' alone (Problem holds it), so it's written into the SQL as it is.
        var rows = leads.Rows.ToList();
        var listed = rows.Count == 0
            ? "select null::text as kind, null::text as lead, null::boolean as issued where false"
            : "values " + string.Join(", ", rows.Select(r => string.Create(CultureInfo.InvariantCulture, $"('{r.Kind}', '{r.Lead}', {(r.Current ? "true" : "false")})")));
        var module = ApiAccessSchema.Installed;
        return $$"""
            do $levee_modules$
            begin
              perform {{CredentialLeadsLock}};
              -- Apart from what reads it: a statement naming a table that isn't there fails before any branch of it is taken.
              if to_regclass('{{schema}}.{{ModuleTable}}') is null then
                -- A schema from before 0.17.0, its leads written as that release wrote them: a migration from then, still pending
                -- when the packages move, runs before the one that upgrades it, whose modules' step then takes these tables over.
                if to_regclass('{{schema}}.{{CredentialLeadTable}}') is null then
                  raise exception 'Levee''s schema in {{schema}} records no modules and keeps no credential leads (an installation from before 0.15.0, or none)'
                    using hint = 'Fix: as the owner, run LeveeSchema.Upgrade (migrationBuilder.UpgradeLeveeSchema() in a migration) before the app''s credential leads.';
                end if;
              elsif exists (select from {{schema}}.{{ModuleTable}} m where m.name = '{{module.Name}}' and m.version > {{module.Version}}) then
                raise exception 'Levee''s module {{module.Name}} in {{schema}} is from a newer release than this one (this package''s {{module.Version}})'
                  using hint = 'Fix: run the owner''s deploy step of the release the newer Hosts run, never an older one''s.';
              -- Installed where it isn't at this release's version: what a migration from before the module calls this for. Otherwise
              -- the leads alone, so a rotation takes no lock on the credentials' tables.
              elsif not exists (select from {{schema}}.{{ModuleTable}} m where m.name = '{{module.Name}}' and m.version >= {{module.Version}}) then
            {{ModuleInstall(schema, [module])}}
              end if;
            do $levee$
            declare v_client text;
            declare v_lead text;
            declare v_table text;
            begin
              if current_setting('transaction_isolation') <> 'read committed' then
                raise exception 'The app''s credential leads are written in a transaction at read committed' using errcode = '25001',
                  hint = 'Fix: run LeveeSchema.CredentialLeads at read committed, Postgres''s default, so it sees every client committed while it waited.';
              end if;
              -- Before anything is read: an adoption, or another schema's first leads, in flight are waited for, never missed.
              perform {{CredentialLeadsLock}};
              -- Until this commits, no client is registered, no key issued and none adopted under the leads it replaces.
              lock table {{schema}}.{{CredentialLeadTable}} in exclusive mode;
              delete from {{schema}}.{{CredentialLeadTable}};
              insert into {{schema}}.{{CredentialLeadTable}} (kind, lead, issued) select l.kind, l.lead, l.issued from ({{listed}}) l(kind, lead, issued);
              -- The exact lead each client was made under, its id less its public id, stays listed: a shorter one starting it would read
              -- the id as no client's.
              select c.client_id into v_client from {{schema}}.{{RegisteredClientTable}} c
                where not c.adopted and not exists (select from {{schema}}.{{CredentialLeadTable}} l
                  where l.kind = '{{Levee.CredentialLeads.RegisteredClient}}' and l.lead = left(c.client_id, length(c.client_id) - {{ApiKeyText.PrefixLength}}))
                limit 1;
              if v_client is not null then
                raise exception 'The registered client % was made under a lead these credential leads drop', v_client using errcode = '23514',
                  hint = 'Fix: keep its lead in RegisteredClients'' Retired (new("<your-lead>_", "<its-lead>_")): a client under it keeps working, and none is issued under it.';
              end if;
              select k.prefix, k.lead into v_client, v_lead from {{schema}}.{{ApiKeyTable}} k
                where k.revoked_at is null and (k.expires_at is null or k.expires_at > now())
                  and not exists (select from {{schema}}.{{CredentialLeadTable}} l where l.kind = '{{Levee.CredentialLeads.ApiKey}}' and l.lead = k.lead)
                limit 1;
              if v_client is not null then
                raise exception 'The API key % was issued under the lead %, which these credential leads drop', v_client, v_lead using errcode = '23514',
                  hint = 'Fix: keep its lead in ApiKeys'' Retired (new("<your-lead>k_", "' || v_lead || '")): a key under it keeps working, and none is issued under it.';
              end if;
              -- An adopted id in any schema of the database, whose clients share one identity provider, never starts with one.
              for v_table in select format('%I.%I', n.nspname, c.relname) from pg_catalog.pg_class c join pg_catalog.pg_namespace n on n.oid = c.relnamespace
                  where c.relname = '{{RegisteredClientTable}}' and c.relkind = 'r' order by 1 loop
                execute format('select c.client_id from %s c where %s and exists (select from {{schema}}.{{CredentialLeadTable}} l where starts_with(c.client_id, l.lead)) limit 1',
                  v_table, case when exists (select from pg_catalog.pg_attribute a where a.attrelid = v_table::regclass and a.attname = 'adopted' and not a.attisdropped)
                    then 'c.adopted' else 'c.client_id !~ ''^lvs_[{{ApiKeyText.Alphabet}}]{{{ApiKeyText.PrefixLength}}}$''' end)
                  into v_client;
                if v_client is not null then
                  raise exception 'The adopted client % starts with one of these credential leads, so it would be read as a client Levee made', v_client
                    using errcode = '23514', hint = 'Fix: a lead no adopted client''s id starts with.';
                end if;
              end loop;
            end $levee$;
            end $levee_modules$;
            """;
    }
}
