using System;
using Levee.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Examples.Adapters.Migrations
{
    /// <inheritdoc />
    public partial class Households : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "households",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Tenant = table.Column<string>(type: "text", nullable: false),
                    Name = table.Column<string>(type: "text", nullable: false),
                    MonthlySavings = table.Column<decimal>(type: "numeric", nullable: false),
                    Savings = table.Column<decimal>(type: "numeric", nullable: false),
                    InputsVersion = table.Column<int>(type: "integer", nullable: false),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_households", x => x.Id);
                });

            migrationBuilder.EnableScopeIsolation(HouseholdModel.HouseholdsTable, "Tenant");

            // begin-snippet: derived-migration
            // A household's forecasts, each stamped with what it was computed from: appended, once per fingerprint and kind,
            // and never changed, whoever asks.
            migrationBuilder.Sql($"""
                create table {HouseholdModel.ForecastsTable} (household_id uuid not null, tenant text not null,
                  inputs_version integer not null, engine integer not null, policy integer not null, quick boolean not null,
                  in_ten_years numeric not null, computed_at timestamptz not null default now(),
                  primary key (household_id, inputs_version, engine, policy, quick));
                """);
            migrationBuilder.EnableScopeIsolation(HouseholdModel.ForecastsTable, "tenant");
            migrationBuilder.MakeAppendOnly(HouseholdModel.ForecastsTable);
            // end-snippet
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql($"drop table {HouseholdModel.ForecastsTable};");

            migrationBuilder.DropTable(
                name: "households");
        }
    }
}
