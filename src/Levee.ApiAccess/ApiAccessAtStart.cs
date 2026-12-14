using System.Runtime.CompilerServices;
using Levee.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace Levee.ApiAccess;

/// <summary>
/// The database's credential leads as the Host declares them: what a write registers a client or issues a key under, and the
/// owner adopts none under. A Host whose own differ would issue or read by leads the database doesn't judge by.
/// </summary>
internal sealed class ApiAccessAtStart(LeveeOptions options) : IModuleCheck
{
    public async Task<IReadOnlyList<string>> AtStartAsync(DbContext db, CancellationToken ct)
    {
        var schema = db.LeveeSchemaName();
        // Read only where the role may: a function it can't run fails the transaction the rest of the start's checks share, and the
        // module's own check has named why.
        if (!await db.Database.SqlQuery<bool>(FormattableStringFactory.Create(
                $"select {string.Join(" and ", LeveeSchema.CredentialLeadFunctions(schema).Select(f => $"coalesce(has_function_privilege(to_regprocedure('{f}'), 'execute'), false)"))} as \"Value\""))
            .SingleAsync(ct))
        {
            return [];
        }
        var declared = options.Leads;
        var installed = CredentialLeads.Of((await db.Database.SqlQuery<LeadRow>(FormattableStringFactory.Create(
                $"select kind as \"Kind\", lead as \"Lead\", issued as \"Issued\" from {schema}.levee_credential_leads()")).ToListAsync(ct))
            .Select(r => (r.Kind, r.Lead, r.Issued)));
        // A client or key made under a lead the table doesn't list (0.14.0's, which its upgrade can't know the app keeps) isn't held to
        // the app's leads, and the owner's next write of them is refused, so it's named before the first one fails, with the one write
        // that keeps it: whatever the Host's leads, a write that drops it is refused.
        var unlisted = await db.Database.SqlQuery<LeadRow>(FormattableStringFactory.Create(
            $"select kind as \"Kind\", lead as \"Lead\", false as \"Issued\" from {schema}.levee_credential_leads_unlisted()")).ToListAsync(ct);
        if (unlisted.Count > 0)
        {
            return [PostgresChecks.CredentialLeadsUnlisted.Format(schema,
                string.Join(", ", unlisted.Select(u => $"{(u.Kind == CredentialLeads.ApiKey ? "API keys" : "registered clients")} under '{u.Lead}'")),
                CredentialLeads.Keeping(declared, installed, unlisted.Select(u => (u.Kind, u.Lead))).Declared())];
        }
        return declared.Same(installed) ? [] : [PostgresChecks.CredentialLeadsDiffer.Format(declared.Declared(), schema, installed.Declared())];
    }

    private sealed class LeadRow
    {
        public string Kind { get; init; } = "";
        public string Lead { get; init; } = "";
        public bool Issued { get; init; }
    }
}
