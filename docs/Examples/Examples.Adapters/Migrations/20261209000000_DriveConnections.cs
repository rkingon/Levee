using Levee.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Examples.Adapters.Migrations;

/// <summary>Members' Acme Drive connections: each row's grant a UUID, its tokens kept by Levee.</summary>
[DbContext(typeof(AppDbContext))]
[Migration("20261209000000_DriveConnections")]
public sealed class DriveConnections : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: DriveModel.DriveTable,
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                Tenant = table.Column<string>(type: "text", nullable: false),
                StartedBy = table.Column<string>(type: "text", nullable: false),
                Attempt = table.Column<Guid>(type: "uuid", nullable: true),
                Grant = table.Column<Guid>(type: "uuid", nullable: false),
                xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false),
            },
            constraints: table => table.PrimaryKey("PK_drive_connections", x => x.Id));
        migrationBuilder.EnableScopeIsolation(DriveModel.DriveTable, "Tenant");
        migrationBuilder.HoldAggregates<AppDbContext>();
    }
}
