using Levee.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Examples.Adapters.Migrations;

[DbContext(typeof(AppDbContext))]
[Migration("20261209000000_Reminders")]
public sealed class Reminders : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "reminders",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                Tenant = table.Column<string>(type: "text", nullable: false),
                Job = table.Column<long>(type: "bigint", nullable: false),
                CalledOff = table.Column<bool>(type: "boolean", nullable: false),
                xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false),
            },
            constraints: table => table.PrimaryKey("PK_reminders", x => x.Id));
        migrationBuilder.EnableScopeIsolation("reminders", "Tenant");
        migrationBuilder.HoldAggregates<AppDbContext>();
    }

    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.DropTable(name: "reminders");
}
