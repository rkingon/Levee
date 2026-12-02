using Levee.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Examples.Adapters.Migrations;

/// <summary>Each tenant's digest for a day, once it went out: what the digest's process stops at on a second run.</summary>
[DbContext(typeof(AppDbContext))]
[Migration("20261201000000_Digests")]
public sealed class Digests : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("create table digests (tenant text not null, day date not null, notes integer not null, primary key (tenant, day));");
        migrationBuilder.EnableScopeIsolation("digests", "tenant");
    }
}
