using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Levee.Identity.Migrations.Users
{
    /// <summary>
    /// A first-party client's challenge: the code it asked to be sent, its own count of tries (a challenge whose code the caps kept
    /// back answers as one whose code went), the registration and app instance it was asked under, and the verification it became,
    /// redeemed once. Kept by the hash of its <c>auth_session</c>, which only the client holds.
    /// </summary>
    [DbContext(typeof(LeveeUsersDb))]
    [Migration("20261219000000_SignInChallenges")]
    internal sealed class SignInChallenges : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
            create table identity.levee_sign_in_challenges (
              id uuid primary key,
              session_hash bytea not null unique check (length(session_hash) = 32),
              client_id text not null check (client_id <> ''),
              registration text not null check (registration <> ''),
              visitor text not null check (visitor <> ''),
              instance_hash bytea,
              channel text not null check (channel in ('email', 'sms')),
              address text not null check (address <> ''),
              code_id uuid,
              attempts integer not null default 0,
              created_at timestamptz not null,
              expires_at timestamptz not null,
              verified_at timestamptz,
              verification_expires_at timestamptz,
              redeemed_at timestamptz
            );
            create index levee_sign_in_challenges_visitor on identity.levee_sign_in_challenges (client_id, visitor, created_at);
            create index levee_sign_in_challenges_expiry on identity.levee_sign_in_challenges (expires_at);
            revoke all on table identity.levee_sign_in_challenges from public;
            """);

        protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
            drop table identity.levee_sign_in_challenges;
            """);
    }
}
