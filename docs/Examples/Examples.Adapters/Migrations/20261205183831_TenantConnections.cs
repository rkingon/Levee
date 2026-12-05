using System;
using Levee.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Examples.Adapters.Migrations
{
    /// <inheritdoc />
    public partial class TenantConnections : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "tenant_connections",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Tenant = table.Column<string>(type: "text", nullable: false),
                    Account = table.Column<byte[]>(type: "bytea", nullable: false),
                    LedgerClient = table.Column<byte[]>(type: "bytea", nullable: true),
                    Enabled = table.Column<bool>(type: "boolean", nullable: false),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_tenant_connections", x => x.Id);
                });

            // begin-snippet: connection-migration
            // A tenant's connections are its own: isolated as every table of the tenant's is.
            migrationBuilder.EnableScopeIsolation(ConnectionModel.ConnectionsTable, "Tenant");
            // end-snippet
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "tenant_connections");
        }
    }
}
