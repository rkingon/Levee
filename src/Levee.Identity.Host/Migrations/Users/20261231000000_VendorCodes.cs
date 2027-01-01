using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Levee.Identity.Migrations.Users
{
    /// <summary>
    /// The vendor's reference to a code it made and checks, beside a hash that's empty: never one Levee compares. A reference is
    /// one challenge's at a time, so a vendor that answers one again for an address never has its code work in two.
    /// </summary>
    [DbContext(typeof(LeveeUsersDb))]
    [Migration("20261231000000_VendorCodes")]
    internal sealed class VendorCodes : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
            alter table identity.levee_sign_in_codes
              add column reference text,
              add constraint levee_sign_in_codes_reference check (reference is null or reference <> '' and hash = ''::bytea);
            create unique index levee_sign_in_codes_reference_held on identity.levee_sign_in_codes (address, reference) where reference is not null;
            """);

        protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
            drop index identity.levee_sign_in_codes_reference_held;
            alter table identity.levee_sign_in_codes drop constraint levee_sign_in_codes_reference, drop column reference;
            """);
    }
}
