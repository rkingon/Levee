using System;
using Levee.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Examples.Adapters.Migrations
{
    /// <inheritdoc />
    public partial class Campaigns : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "campaigns",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Tenant = table.Column<string>(type: "text", nullable: false),
                    Name = table.Column<string>(type: "text", nullable: false),
                    Rate = table.Column<decimal>(type: "numeric", nullable: false),
                    Allowance = table.Column<decimal>(type: "numeric", nullable: false),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_campaigns", x => x.Id);
                });

            migrationBuilder.EnableScopeIsolation(CampaignModel.CampaignsTable, "Tenant");

            // begin-snippet: derived-migration
            // A campaign's estimates, each stamped with what it was computed from (its inputs' fingerprint, the engine and the
            // policy): appended, once per fingerprint and kind, and never changed, whoever asks.
            migrationBuilder.Sql($"""
                create table {CampaignModel.EstimatesTable} (campaign_id uuid not null, tenant text not null,
                  inputs text not null, engine integer not null, policy integer not null, quick boolean not null,
                  cost numeric not null, computed_at timestamptz not null default now(),
                  primary key (campaign_id, inputs, engine, policy, quick));
                """);
            migrationBuilder.EnableScopeIsolation(CampaignModel.EstimatesTable, "tenant");
            migrationBuilder.MakeAppendOnly(CampaignModel.EstimatesTable);
            // end-snippet
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql($"drop table {CampaignModel.EstimatesTable};");

            migrationBuilder.DropTable(
                name: "campaigns");
        }
    }
}
