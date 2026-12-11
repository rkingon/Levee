using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Levee.Identity.Migrations.Users
{
    /// <summary>
    /// A guest a web started server-to-server: the web's client, so only that web merges it, and no browser's cookie, link or
    /// proof ever carries it.
    /// </summary>
    [DbContext(typeof(LeveeUsersDb))]
    [Migration("20261212000000_WebGuests")]
    internal sealed class WebGuests : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
            alter table identity.levee_guests add column web_client text check (web_client <> '');
            """);

        protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
            alter table identity.levee_guests drop column web_client;
            """);
    }
}
