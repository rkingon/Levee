using Levee.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Examples.Adapters.Migrations;

[DbContext(typeof(AppDbContext))]
[Migration("20261129000000_Notes")]
public sealed class Notes : Migration
{
    // begin-snippet: postgres-migration
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddLeveeSchema(); // Levee's functions and its audit, made where they're missing
        migrationBuilder.CreateTable("notes", table => new
        {
            Id = table.Column<Guid>(type: "uuid"),
            Tenant = table.Column<string>(type: "text"),
            Text = table.Column<string>(type: "text"),
            CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone"),
        }, constraints: table => table.PrimaryKey("PK_notes", x => x.Id));
        // begin-snippet: scope-isolation
        migrationBuilder.EnableScopeIsolation("notes", "Tenant"); // a tenant's operations see and write only its rows
        // end-snippet
    }
    // end-snippet
}
