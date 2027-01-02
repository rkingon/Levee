using Levee.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Examples.Adapters;

/// <summary>What a closed account's rows become, table by table, as the migration that makes each table says it.</summary>
internal static class AccountEnding
{
    public static void Declare(MigrationBuilder migrationBuilder)
    {
        // begin-snippet: partition-ending-migration
        migrationBuilder.KeepAfterEnding("bills", "Invoices are kept seven years for the tax authority.", KeptFor.Days(2555));
        migrationBuilder.RemoveAtEnding("digests"); // every mode's and holder's rows, which the handler doesn't reach
        // end-snippet
    }
}
