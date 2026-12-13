using Levee.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Examples.Adapters;

// What a migration of an app whose partitions read a plan the platform sets, and belong to organizations, installs. No
// migration of the docs' runs it: their tests write each partition's parent into Levee's mapping themselves, which a
// table naming the parents would keep in step with its own rows.
internal static class PartitionPolicies
{
    internal static void Up(MigrationBuilder migrationBuilder)
    {
        // begin-snippet: partition-read-only-migration
        migrationBuilder.EnableScopePartitionReadOnly("plans", "Tenant"); // each partition reads its plan; only the platform sets it
        // end-snippet

        // begin-snippet: scope-parents-migration
        // The projects' table names each project's organization, under a policy only the platform writes; then each of an
        // organization's own tables is read by every project under it.
        migrationBuilder.EnableScopePartitionReadOnly("projects", "Id");
        migrationBuilder.EnableScopeParents("projects", "Id", "OrganizationId");
        migrationBuilder.EnableScopeParentIsolation("organization_members", "OrganizationId");
        // end-snippet
    }
}
