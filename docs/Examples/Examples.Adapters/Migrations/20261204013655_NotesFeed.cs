using Levee.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Examples.Adapters.Migrations
{
    /// <inheritdoc />
    public partial class NotesFeed : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // begin-snippet: feed-migration
            migrationBuilder.AddColumn<ulong>(
                name: "levee_txid",
                table: "notes",
                type: "xid8",
                nullable: false,
                defaultValueSql: "pg_current_xact_id()");

            migrationBuilder.CreateIndex(
                name: "IX_notes_levee_txid_Id",
                table: "notes",
                columns: new[] { "levee_txid", "Id" });

            migrationBuilder.EnableFeed("notes", "Id"); // each insert's transaction its own, and kept with the key
            // end-snippet
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_notes_levee_txid_Id",
                table: "notes");

            migrationBuilder.DropColumn(
                name: "levee_txid",
                table: "notes");
        }
    }
}
