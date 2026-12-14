using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Levee.Identity.Migrations.Users
{
    /// <summary>
    /// The sessions each web keeps for its browsers, by client and a hash of the browser's id: the web's sealed state, the
    /// version a write must name to replace it, and when it expires, swept a day after. And each refresh of one, by the
    /// refresh token it redeemed: the answer it was given, sealed, given again to the same token for that session, the
    /// latest two kept whole and the rest only known, swept once their refresh token could no longer be presented.
    /// </summary>
    [DbContext(typeof(LeveeUsersDb))]
    [Migration("20261216000000_WebSessions")]
    internal sealed class WebSessions : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
            create table identity.levee_web_sessions (
              client_id text not null check (client_id <> ''),
              key text not null check (length(key) = 43),
              version text not null check (length(version) between 16 and 64),
              state bytea not null,
              expires_at timestamptz not null,
              primary key (client_id, key)
            );
            create index levee_web_sessions_expires on identity.levee_web_sessions (expires_at);
            revoke all on table identity.levee_web_sessions from public;
            create table identity.levee_web_refreshes (
              client_id text not null check (client_id <> ''),
              key text not null check (length(key) = 43),
              presented bytea not null check (length(presented) = 32),
              response bytea,
              issued_at timestamptz not null,
              expires_at timestamptz,
              created_at timestamptz not null,
              primary key (client_id, presented)
            );
            create index levee_web_refreshes_session on identity.levee_web_refreshes (client_id, key, created_at);
            create index levee_web_refreshes_created on identity.levee_web_refreshes (created_at);
            revoke all on table identity.levee_web_refreshes from public;
            """);

        protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("drop table identity.levee_web_refreshes; drop table identity.levee_web_sessions;");
    }
}
