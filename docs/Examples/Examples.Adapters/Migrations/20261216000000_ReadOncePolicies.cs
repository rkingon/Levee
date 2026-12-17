using Levee.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Examples.Adapters.Migrations;

/// <summary>Levee 0.18's schema: each of Levee's calls in the tables' policies read once a statement, every one an earlier release's installer wrote moved.</summary>
[DbContext(typeof(AppDbContext))]
[Migration("20261216000000_ReadOncePolicies")]
public sealed class ReadOncePolicies : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.UpgradeLeveeSchema();
}
