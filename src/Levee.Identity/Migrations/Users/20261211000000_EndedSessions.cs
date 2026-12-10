using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Levee.Identity.Migrations.Users
{
    /// <summary>
    /// Each provider sign-in (<c>sid</c>) ended, for every client it reached: when, whether its person signed out (confirmed),
    /// and whether the app's sign-out operation was told, or given up on past the dispatcher's replay window. Kept, not swept:
    /// what bounds every credential that could still carry a sid isn't recorded.
    /// </summary>
    [DbContext(typeof(LeveeUsersDb))]
    [Migration("20261211000000_EndedSessions")]
    internal sealed class EndedSessions : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
            create table identity.levee_ended_sessions (
              session text primary key check (session <> ''),
              subject text not null check (subject <> ''),
              ended_at timestamptz not null,
              signed_out_at timestamptz,
              told_at timestamptz,
              stranded_at timestamptz
            );
            create index levee_ended_sessions_untold on identity.levee_ended_sessions (signed_out_at)
              where signed_out_at is not null and told_at is null and stranded_at is null;
            revoke all on table identity.levee_ended_sessions from public;
            """);

        protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("drop table identity.levee_ended_sessions;");
    }
}
