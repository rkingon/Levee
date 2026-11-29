using Levee.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Examples.Adapters;

// begin-snippet: team-migration
public sealed class AddTeams : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        // The tables first, as `dotnet ef migrations add` writes them from the model; then each isolated, and the child held to its root's scope.
        migrationBuilder.EnableScopeIsolation(AppDbContext.TeamsTable, "tenant");
        migrationBuilder.EnableScopeIsolation(AppDbContext.MembersTable, "tenant");
        migrationBuilder.HoldChildToRoot(AppDbContext.MembersTable, "team_id", AppDbContext.TeamsTable, "id", "tenant");
    }
}
// end-snippet
