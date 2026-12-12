using System;
using Levee.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Examples.Adapters.Migrations
{
    /// <inheritdoc />
    public partial class SignOnProviders : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "sign_on_providers",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Tenant = table.Column<string>(type: "text", nullable: false),
                    Issuer = table.Column<string>(type: "text", nullable: false),
                    ClientId = table.Column<string>(type: "text", nullable: false),
                    Client = table.Column<byte[]>(type: "bytea", nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_sign_on_providers", x => x.Id);
                });

            // begin-snippet: tenant-sign-on-migration
            // A tenant's provider is its own: isolated as each of the tenant's tables is, so its owner's write keeps it and
            // sign-in reads it, and its secret, in the tenant's scope alone.
            migrationBuilder.EnableScopeIsolation(SignOnModel.ProvidersTable, "Tenant");
            migrationBuilder.HoldAggregates<AppDbContext>();
            // end-snippet
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "sign_on_providers");
        }
    }
}
