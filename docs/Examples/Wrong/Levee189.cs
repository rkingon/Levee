// fires: LEVEE189
// role: Adapter
using Levee.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Examples.Wrong.Levee189;

internal sealed class Invoices : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        // begin-snippet: levee189-wrong
        // The column's type, as it was written before 0.15.0: the third place is now the schema Levee's functions are in.
        migrationBuilder.EnableScopeIsolation("invoices", "TenantId", "uuid");
        // end-snippet
    }
}
