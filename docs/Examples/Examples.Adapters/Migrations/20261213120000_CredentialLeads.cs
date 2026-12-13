using Levee.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Examples.Adapters.Migrations;

/// <summary>The prefixes of the credentials the app hands out, as its composition declares them.</summary>
[DbContext(typeof(AppDbContext))]
[Migration("20261213120000_CredentialLeads")]
public sealed class CredentialLeads : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        // begin-snippet: credential-leads-migration
        // The leads written here as they are, never read from the composition: a migration is what the database was at its
        // time, and a later change of the leads is a migration of its own. After Levee's schema is brought up to this release,
        // which keeps them. The Host doesn't start where its leads differ.
        migrationBuilder.UpgradeLeveeSchema();
        migrationBuilder.Sql(LeveeSchema.CredentialLeads(new Levee.CredentialLeads
        {
            RegisteredClients = new("examples_"),
            ThirdPartyClients = new("examplesc_"),
            ApiKeys = new("examplesk_"),
        }));
        // end-snippet
    }
}
