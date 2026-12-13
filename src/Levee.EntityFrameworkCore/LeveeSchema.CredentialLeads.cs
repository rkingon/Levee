using System.Globalization;

namespace Levee.EntityFrameworkCore;

public static partial class LeveeSchema
{
    /// <summary>The leads of the credentials the app hands out (<see cref="Levee.CredentialLeads"/>), as the owner wrote them.</summary>
    internal const string CredentialLeadTable = "levee_credential_lead";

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
            do $levee$
            begin
              if to_regprocedure('{{schema}}.levee_runtime()') is not null then
                execute format('grant execute on function {{string.Join(", ", CredentialLeadFunctions(schema))}} to %I', {{schema}}.levee_runtime());
              end if;
            end $levee$;
            """;

    /// <summary>The functions the runtime role reads the app's credential leads through.</summary>
    internal static string[] CredentialLeadFunctions(string schema) => [$"{schema}.levee_credential_leads()"];

    /// <summary>
    /// Writes <paramref name="leads"/> as the app's credential leads, in place of what was there: run by the schema's owner after
    /// <see cref="Create"/> or <see cref="Upgrade"/>, in a migration (<c>migrationBuilder.Sql(LeveeSchema.CredentialLeads(...))</c>,
    /// the leads written there as literals) or a Tool, with the leads the app declares (<c>o.CredentialLeads(...)</c>), whose
    /// Host doesn't start where they differ. Refused, in a transaction at read committed, while a client Levee made is under a
    /// registered client's lead these drop (keep it in <see cref="CredentialLead.Retired"/>), or an adopted client's id, in any schema
    /// of the database, starts with one of them. Safe to run again.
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
        return $$"""
            do $levee$
            declare v_client text;
            declare v_table text;
            begin
              if current_setting('transaction_isolation') <> 'read committed' then
                raise exception 'The app''s credential leads are written in a transaction at read committed' using errcode = '25001',
                  hint = 'Fix: run LeveeSchema.CredentialLeads at read committed, Postgres''s default, so it sees every client committed while it waited.';
              end if;
              -- Until this commits, no client is registered and none adopted under the leads it replaces.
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
            """;
    }
}
