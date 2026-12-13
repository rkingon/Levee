using System;
using Levee.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Examples.Adapters.Migrations
{
    /// <inheritdoc />
    public partial class SignOnDomains : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "sign_on_domains",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Tenant = table.Column<string>(type: "text", nullable: false),
                    Provider = table.Column<Guid>(type: "uuid", nullable: false),
                    Name = table.Column<string>(type: "text", nullable: false),
                    Verified = table.Column<bool>(type: "boolean", nullable: false),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_sign_on_domains", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_sign_on_domains_Tenant_Name",
                table: "sign_on_domains",
                columns: new[] { "Tenant", "Name" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "sign_on_domains_one_verified",
                table: "sign_on_domains",
                column: "Name",
                unique: true,
                filter: "\"Verified\"");

            // A tenant's claims are its own; the index above still holds across every tenant's rows.
            migrationBuilder.EnableScopeIsolation(SignOnModel.DomainsTable, "Tenant");
            migrationBuilder.HoldAggregates<AppDbContext>();
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "sign_on_domains");
        }
    }
}
