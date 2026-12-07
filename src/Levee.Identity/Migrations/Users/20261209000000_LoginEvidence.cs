using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Levee.Identity.Migrations.Users
{
    /// <summary>
    /// Each login's attachment and, where the app trusts its provider to vouch for an email, the provider's last answer: its
    /// claims (null where they vouch for nothing: its scheme isn't trusted, the answer was too large, or two answers that
    /// can't be ordered disagree), when the provider issued it, so a late one never overwrites a newer, and when the login was
    /// attached, so no answer issued before belongs to it. Kept with the login row itself, so it ends with it (unlinked,
    /// stripped from a guest, its account removed) and never outlives it to name someone else.
    /// </summary>
    [DbContext(typeof(LeveeUsersDb))]
    [Migration("20261209000000_LoginEvidence")]
    internal sealed class LoginEvidenceTable : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
            create table identity.levee_login_evidence (
              login_provider character varying(128) not null,
              provider_key character varying(128) not null,
              claims jsonb,
              answered_at timestamptz not null,
              attached_at timestamptz not null,
              primary key (login_provider, provider_key),
              foreign key (login_provider, provider_key) references identity."AspNetUserLogins" ("LoginProvider", "ProviderKey") on delete cascade
            );
            revoke all on table identity.levee_login_evidence from public;
            """);

        protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("drop table identity.levee_login_evidence;");
    }
}
