using Levee.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Examples.Adapters.Migrations;

/// <summary>
/// Levee 0.21's schema (a consent the app confirms, and one a person gives for an agent), and the tenant's agents' Acme Drive
/// connections, each held to its agent.
/// </summary>
[DbContext(typeof(AppDbContext))]
[Migration("20261223000000_AgentDriveConnections")]
public sealed class AgentDriveConnections : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.UpgradeLeveeSchema();
        migrationBuilder.CreateTable(
            name: AgentDriveModel.AgentDriveTable,
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                Tenant = table.Column<string>(type: "text", nullable: false),
                Agent = table.Column<string>(type: "text", nullable: false),
                Grant = table.Column<Guid>(type: "uuid", nullable: false),
                Account = table.Column<string>(type: "text", nullable: true),
                Consent = table.Column<string>(type: "text", nullable: true),
                xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false),
            },
            constraints: table => table.PrimaryKey("PK_agent_drive_connections", x => x.Id));
        migrationBuilder.EnableScopeIsolation(AgentDriveModel.AgentDriveTable, "Tenant");
        migrationBuilder.EnableScopeHolderIsolation(AgentDriveModel.AgentDriveTable, "Agent");
        migrationBuilder.HoldAggregates<AppDbContext>();
    }
}
