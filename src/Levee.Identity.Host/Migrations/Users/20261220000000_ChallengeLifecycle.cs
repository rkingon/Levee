using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Levee.Identity.Migrations.Users
{
    /// <summary>
    /// A first-party challenge's lifecycle held by the table as well as by its store: verified only with a code and a verification
    /// lifetime, redeemed only once verified, its tries never below none. Every row an earlier release wrote already holds.
    /// </summary>
    [DbContext(typeof(LeveeUsersDb))]
    [Migration("20261220000000_ChallengeLifecycle")]
    internal sealed class ChallengeLifecycle : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
            alter table identity.levee_sign_in_challenges
              add constraint levee_sign_in_challenges_attempts check (attempts >= 0),
              add constraint levee_sign_in_challenges_lifetime check (expires_at > created_at),
              add constraint levee_sign_in_challenges_verified check (case when verified_at is null then verification_expires_at is null
                else code_id is not null and verification_expires_at is not null and verification_expires_at > verified_at end),
              add constraint levee_sign_in_challenges_redeemed check (redeemed_at is null or verified_at is not null);
            """);

        protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
            alter table identity.levee_sign_in_challenges
              drop constraint levee_sign_in_challenges_attempts,
              drop constraint levee_sign_in_challenges_lifetime,
              drop constraint levee_sign_in_challenges_verified,
              drop constraint levee_sign_in_challenges_redeemed;
            """);
    }
}
