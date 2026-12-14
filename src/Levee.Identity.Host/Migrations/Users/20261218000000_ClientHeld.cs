using Levee.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Levee.Identity.Migrations.Users
{
    /// <summary>
    /// What the owner's adoption of a registered client (<c>LeveeOwner.AdoptClientAsync</c>, in any schema of the database) asks of
    /// this store, which Levee's core never reads itself: <c>application</c> where an application holds the client's id and isn't
    /// the copy of row <c>p_row</c>, <c>subject</c> where the subject its tokens would name it by is an application's id or an
    /// account's, else null. The owner's alone: no role is granted it.
    /// </summary>
    [DbContext(typeof(LeveeUsersDb))]
    [Migration("20261218000000_ClientHeld")]
    internal sealed class ClientHeld : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql($$"""
            create or replace function {{IdentitySchema.Name}}.{{IdentitySchema.ClientHeld}}(p_client_id text, p_row uuid, p_subject text) returns text
              language plpgsql stable
              set search_path = pg_catalog, pg_temp
              as $$
              declare v_properties text;
              declare v_copy boolean;
              begin
                -- OpenIddict's tables are its own context's, migrated after this one's.
                if to_regclass('{{IdentitySchema.Name}}."OpenIddictApplications"') is not null then
                  for v_properties in select coalesce(a."Properties", '') from {{IdentitySchema.Name}}."OpenIddictApplications" a where a."ClientId" = p_client_id loop
                    -- Only the row's own copy, made at its first token, may hold the id; properties that aren't JSON are no copy.
                    begin
                      v_copy := (v_properties::jsonb ->> '{{ClientText.CopyProperty}}')::uuid = p_row;
                    exception when others then
                      v_copy := false;
                    end;
                    if v_copy is not true then
                      return 'application';
                    end if;
                  end loop;
                  if exists (select from {{IdentitySchema.Name}}."OpenIddictApplications" a where a."ClientId" = p_subject) then
                    return 'subject';
                  end if;
                end if;
                if exists (select from {{IdentitySchema.Name}}."AspNetUsers" u where u."Id" = p_subject) then
                  return 'subject';
                end if;
                return null;
              end $$;
            revoke all on function {{IdentitySchema.Name}}.{{IdentitySchema.ClientHeld}}(text, uuid, text) from public;
            """);

        protected override void Down(MigrationBuilder migrationBuilder) =>
            migrationBuilder.Sql($"drop function if exists {IdentitySchema.Name}.{IdentitySchema.ClientHeld}(text, uuid, text);");
    }
}
