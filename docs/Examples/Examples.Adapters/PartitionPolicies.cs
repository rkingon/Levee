using Levee.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Examples.Adapters;

// What a migration of an app whose partitions read a plan the platform sets, belong to organizations, and hold agents' rows, installs. No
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

        // begin-snippet: parent-writes-migration
        // The organization's own profile, which its members change at its level, each the rows of the organization their
        // membership pins; its members' list beside it stays the platform's to write.
        migrationBuilder.EnableScopeParentWrites("organization_profiles", "OrganizationId");
        // end-snippet

        // begin-snippet: holder-migration
        // Each agent's connections in its project: the project's scope first, then the holder inside it. A row with no holder is the project's.
        migrationBuilder.EnableScopeIsolation("agent_connections", "Project");
        migrationBuilder.EnableScopeHolderIsolation("agent_connections", "Holder");
        // end-snippet
    }
}
