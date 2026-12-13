using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Levee.Identity.Migrations.Users
{
    /// <summary>
    /// A guest's session ended because another guest's replaced it on its browser: the session that replaced it, so the same
    /// replacement asked again goes on, while a session ended outright (a sign-out) is replaced by nothing.
    /// </summary>
    [DbContext(typeof(LeveeUsersDb))]
    [Migration("20261215000000_SessionReplacements")]
    internal sealed class SessionReplacements : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
            alter table identity.levee_ended_sessions add column replaced_by text check (replaced_by <> '');
            """);

        protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
            alter table identity.levee_ended_sessions drop column replaced_by;
            """);
    }
}
