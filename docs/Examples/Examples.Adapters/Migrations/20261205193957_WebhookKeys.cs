using System;
using Levee.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Examples.Adapters.Migrations
{
    /// <inheritdoc />
    public partial class WebhookKeys : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "NewestWebhookKeyIsB",
                table: "tenant_connections",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<byte[]>(
                name: "WebhookKeyA",
                table: "tenant_connections",
                type: "bytea",
                nullable: true);

            migrationBuilder.AddColumn<byte[]>(
                name: "WebhookKeyB",
                table: "tenant_connections",
                type: "bytea",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "platform_accounts",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Vendor = table.Column<string>(type: "text", nullable: false),
                    WebhookKeyA = table.Column<byte[]>(type: "bytea", nullable: true),
                    WebhookKeyB = table.Column<byte[]>(type: "bytea", nullable: true),
                    NewestWebhookKeyIsB = table.Column<bool>(type: "boolean", nullable: false),
                    Enabled = table.Column<bool>(type: "boolean", nullable: false),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_platform_accounts", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "text_lines",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Organization = table.Column<string>(type: "text", nullable: false),
                    Profile = table.Column<string>(type: "text", nullable: false),
                    WebhookKeyA = table.Column<byte[]>(type: "bytea", nullable: true),
                    WebhookKeyB = table.Column<byte[]>(type: "bytea", nullable: true),
                    NewestWebhookKeyIsB = table.Column<bool>(type: "boolean", nullable: false),
                    Enabled = table.Column<bool>(type: "boolean", nullable: false),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_text_lines", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_platform_accounts_Vendor",
                table: "platform_accounts",
                column: "Vendor",
                unique: true);

            // begin-snippet: webhook-accounts-migration
            // An organization's lines are its own rows, read by its projects and written by the platform; the platform's accounts
            // are every scope's, written by the platform alone. Each table's isolation is where its deliveries are bound.
            migrationBuilder.EnableScopeParentIsolation(ConnectionModel.TextLinesTable, "Organization");
            migrationBuilder.ShareAcrossScopes(ConnectionModel.PlatformAccountsTable);
            // end-snippet
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "platform_accounts");

            migrationBuilder.DropTable(
                name: "text_lines");

            migrationBuilder.DropColumn(
                name: "NewestWebhookKeyIsB",
                table: "tenant_connections");

            migrationBuilder.DropColumn(
                name: "WebhookKeyA",
                table: "tenant_connections");

            migrationBuilder.DropColumn(
                name: "WebhookKeyB",
                table: "tenant_connections");
        }
    }
}
