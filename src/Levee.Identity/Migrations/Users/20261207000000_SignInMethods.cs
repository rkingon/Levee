using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Levee.Identity.Migrations.Users
{
    /// <summary>
    /// Sign-in's methods: one-time codes (email, text) and guests, Levee's own tables beside Identity's, which no entity of
    /// the context maps (the store maps Identity's entities alone), read and written by SQL on the identity role's
    /// connection; and an address that's confirmed names one account, held by the database.
    /// </summary>
    [DbContext(typeof(LeveeUsersDb))]
    [Migration("20261207000000_SignInMethods")]
    internal sealed class SignInMethodsTables : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
            create table identity.levee_sign_in_codes (
              id uuid primary key,
              address text not null check (address <> ''),
              purpose text not null check (purpose <> ''),
              client text,
              key bytea not null,
              hash bytea not null,
              created_at timestamptz not null default now(),
              expires_at timestamptz not null,
              attempts integer not null default 0,
              consumed_at timestamptz
            );
            create index levee_sign_in_codes_address on identity.levee_sign_in_codes (address, purpose, created_at desc);
            create index levee_sign_in_codes_client on identity.levee_sign_in_codes (client, created_at) where client is not null;
            revoke all on table identity.levee_sign_in_codes from public;
            -- A guest, kept past its account (no key to it): a promotion's decision, recorded before the app's operation is
            -- sent, so a stop between the two resumes; and every guest a client address started this hour, for its quota.
            create table identity.levee_guests (
              subject text primary key check (subject <> ''),
              client text,
              created_at timestamptz not null default now(),
              member text check (member <> ''),
              proof text check (proof <> ''),
              decided_at timestamptz,
              promoted_at timestamptz,
              deleted_at timestamptz
            );
            create index levee_guests_client on identity.levee_guests (client, created_at) where client is not null;
            -- An address a pending promotion confirms is reserved for it alone.
            create unique index levee_guests_pending_proof on identity.levee_guests (proof)
              where proof is not null and promoted_at is null and deleted_at is null;
            revoke all on table identity.levee_guests from public;
            do $$
            begin
              if exists (select 1 from identity."AspNetUsers" where "EmailConfirmed" group by "NormalizedEmail" having count(*) > 1)
                or exists (select 1 from identity."AspNetUsers" where "PhoneNumberConfirmed" group by "PhoneNumber" having count(*) > 1) then
                raise exception 'Two accounts have the same confirmed email or phone number, and an address that''s confirmed names one account'
                  using hint = 'Fix: as the owner, merge or unconfirm the duplicates (select "NormalizedEmail" from identity."AspNetUsers" where "EmailConfirmed" group by 1 having count(*) > 1), then deploy again.';
              end if;
            end $$;
            create unique index levee_users_confirmed_email on identity."AspNetUsers" ("NormalizedEmail") where "EmailConfirmed";
            create unique index levee_users_confirmed_phone on identity."AspNetUsers" ("PhoneNumber") where "PhoneNumberConfirmed";
            """);

        protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
            drop index identity.levee_users_confirmed_phone;
            drop index identity.levee_users_confirmed_email;
            drop table identity.levee_guests;
            drop table identity.levee_sign_in_codes;
            """);
    }
}
