using Levee.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Examples.Adapters.Migrations;

/// <summary>A member's Drive consent begun by Levee, which keeps its attempt: the row's own attempt goes, and Levee's schema keeps them.</summary>
[DbContext(typeof(AppDbContext))]
[Migration("20261214130000_ConsentAttempts")]
public sealed class ConsentAttempts : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.UpgradeLeveeSchema();
        migrationBuilder.DropColumn(name: "Attempt", table: "drive_connections");
    }
}
