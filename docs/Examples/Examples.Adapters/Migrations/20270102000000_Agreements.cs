using Levee.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Examples.Adapters.Migrations;

/// <summary>
/// Levee 0.37's schema (a partition's ending and an account's), each person's agreement, and what an ended account's rows become.
/// </summary>
[DbContext(typeof(AppDbContext))]
[Migration("20270102000000_Agreements")]
public sealed class Agreements : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.UpgradeLeveeSchema();
        migrationBuilder.CreateTable(
            name: AgreementModel.AgreementsTable,
            columns: table => new
            {
                Account = table.Column<string>(type: "text", nullable: false),
                AgreedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                Phone = table.Column<string>(type: "text", nullable: true),
                ClosedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false),
            },
            constraints: table => table.PrimaryKey("PK_agreements", x => x.Account));
        migrationBuilder.EnableScopeIsolation(AgreementModel.AgreementsTable, "Account");
        // begin-snippet: partition-ending-migration
        // What an ended account's rows become, each the owner's to declare: kept for a reason and a period, or removed.
        migrationBuilder.KeepAfterEnding("agreements", "What a person agreed to is kept seven years for the regulator.", KeptFor.Days(2555));
        migrationBuilder.RemoveAtEnding("notes"); // every mode's and holder's rows, which the handler doesn't reach
        // end-snippet
        migrationBuilder.HoldAggregates<AppDbContext>();
    }
}
