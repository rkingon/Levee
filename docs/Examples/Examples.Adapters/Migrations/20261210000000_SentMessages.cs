using Levee.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Examples.Adapters.Migrations;

[DbContext(typeof(AppDbContext))]
[Migration("20261210000000_SentMessages")]
public sealed class SentMessages : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "sent_messages",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                Connection = table.Column<Guid>(type: "uuid", nullable: false),
                Tenant = table.Column<string>(type: "text", nullable: false),
                AcmeId = table.Column<string>(type: "text", nullable: false),
                SentAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                Status = table.Column<string>(type: "text", nullable: false),
                StatusSequence = table.Column<long>(type: "bigint", nullable: false),
                Settled = table.Column<bool>(type: "boolean", nullable: false),
                xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false),
            },
            constraints: table => table.PrimaryKey("PK_sent_messages", x => x.Id));
        migrationBuilder.EnableScopeIsolation("sent_messages", "Tenant");
        migrationBuilder.HoldAggregates<AppDbContext>();
    }

    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.DropTable(name: "sent_messages");
}
