using Levee.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Examples.Adapters.Migrations;

/// <summary>Every aggregate the model maps, held by Levee's triggers whatever writes it.</summary>
[DbContext(typeof(AppDbContext))]
[Migration("20261208000000_HoldAggregates")]
public sealed class HoldAggregates : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        // begin-snippet: hold-aggregates
        // From the context's model: each root's table and each child table get Levee's triggers. Called again in the migration
        // that adds an aggregate, a child table or renames one of their columns, since the Host doesn't start until it is.
        migrationBuilder.UpgradeLeveeSchema();
        migrationBuilder.HoldAggregates<AppDbContext>();
        // end-snippet
    }
}
