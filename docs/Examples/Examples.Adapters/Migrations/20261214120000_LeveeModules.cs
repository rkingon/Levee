using Levee.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Examples.Adapters.Migrations;

/// <summary>Levee's schema brought up to the release that records its modules, before the Tool installs the first the app composes.</summary>
[DbContext(typeof(AppDbContext))]
[Migration("20261214120000_LeveeModules")]
public sealed class LeveeModules : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.UpgradeLeveeSchema();
}
