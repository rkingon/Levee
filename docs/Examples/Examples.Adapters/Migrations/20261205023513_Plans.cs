using System;
using Levee.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Examples.Adapters.Migrations
{
    /// <inheritdoc />
    public partial class Plans : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "plans",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Tenant = table.Column<string>(type: "text", nullable: false),
                    Name = table.Column<string>(type: "text", nullable: false),
                    Rate = table.Column<decimal>(type: "numeric", nullable: false),
                    Budget = table.Column<decimal>(type: "numeric", nullable: false),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_plans", x => x.Id);
                });

            migrationBuilder.EnableScopeIsolation(PlanModel.PlansTable, "Tenant");

            // begin-snippet: derived-migration
            // A plan's estimates, each stamped with what it was computed from (its inputs' fingerprint, the engine and the
            // policy): appended, once per fingerprint and kind, and never changed, whoever asks.
            migrationBuilder.Sql($"""
                create table {PlanModel.EstimatesTable} (plan_id uuid not null, tenant text not null,
                  inputs text not null, engine integer not null, policy integer not null, quick boolean not null,
                  cost numeric not null, computed_at timestamptz not null default now(),
                  primary key (plan_id, inputs, engine, policy, quick));
                """);
            migrationBuilder.EnableScopeIsolation(PlanModel.EstimatesTable, "tenant");
            migrationBuilder.MakeAppendOnly(PlanModel.EstimatesTable);
            // end-snippet
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql($"drop table {PlanModel.EstimatesTable};");

            migrationBuilder.DropTable(
                name: "plans");
        }
    }
}
