using System.Globalization;

namespace Levee.Analyzers.Tests;

/// <summary>
/// An isolation's schema is named (LEVEE189): passed third by position, a column's type written as it was before 0.15.0
/// compiles as the schema Levee's functions are in.
/// </summary>
public sealed class IsolationRuleTests
{
    private const string Installers = """
        namespace Microsoft.EntityFrameworkCore.Migrations { public class MigrationBuilder { } }
        namespace Levee.EntityFrameworkCore
        {
            using Microsoft.EntityFrameworkCore.Migrations;
            public static class LeveeMigrationBuilderExtensions
            {
                public static MigrationBuilder EnableScopeIsolation(this MigrationBuilder m, string table, string column, string schema = "public") => m;
                public static MigrationBuilder EnableScopePartitionIsolation(this MigrationBuilder m, string table, string column, string schema = "public") => m;
                public static MigrationBuilder EnableScopePartitionReadOnly(this MigrationBuilder m, string table, string column, string schema = "public") => m;
                public static MigrationBuilder EnableScopeParentIsolation(this MigrationBuilder m, string table, string column, string schema = "public") => m;
                public static MigrationBuilder ShareAcrossScopes(this MigrationBuilder m, string table, string schema = "public") => m;
            }
            public static class LeveeSchema
            {
                public static string Isolation(string table, string column, string schema = "public") => "";
                public static string ParentIsolation(string table, string column, string schema = "public") => "";
                public static string Shared(string table, string schema = "public") => "";
            }
        }
        """;

    private static async Task<IReadOnlyList<string>> Refused(string role, string statement)
    {
        var output = await Probe.CompileAsync(role, $$"""
            using Levee.EntityFrameworkCore;
            using Microsoft.EntityFrameworkCore.Migrations;
            {{Installers}}
            public static class Migration { public static void Up(MigrationBuilder migrationBuilder, string type) { {{statement}} } }
            """, "App", GeneratorTests.Levee);
        return [.. output.Errors.Where(e => e.Id == "LEVEE189").Select(e => e.GetMessage(CultureInfo.InvariantCulture))];
    }

    [Theory]
    [InlineData("Adapter", "migrationBuilder.EnableScopeIsolation(\"invoices\", \"TenantId\", \"uuid\");", "migrationBuilder.EnableScopeIsolation", "\"uuid\"")]
    [InlineData("Adapter", "migrationBuilder.EnableScopePartitionReadOnly(\"plans\", \"Tenant\", type);", "migrationBuilder.EnableScopePartitionReadOnly", "type")]
    [InlineData("Adapter", "LeveeMigrationBuilderExtensions.EnableScopeParentIsolation(migrationBuilder, \"org_members\", \"OrganizationId\", \"integer\");",
        "migrationBuilder.EnableScopeParentIsolation", "\"integer\"")]
    [InlineData("Tool", "_ = LeveeSchema.Isolation(\"notes\", \"Tenant\", \"text\");", "LeveeSchema.Isolation", "\"text\"")]
    [InlineData("PipelineTest", "_ = LeveeSchema.ParentIsolation(\"org_members\", \"org\", \"billing\");", "LeveeSchema.ParentIsolation", "\"billing\"")]
    public async Task A_schema_passed_by_position_is_refused_with_the_call_it_was_given_to(string role, string statement, string call, string given)
    {
        var message = Assert.Single(await Refused(role, statement));

        Assert.StartsWith($"{call} is given {given} third, by position", message, StringComparison.Ordinal);
        Assert.Contains($"Fix: drop it, {call}(\"<your_table>\", \"<YourScopeColumn>\")", message, StringComparison.Ordinal);
        Assert.Contains($"{call}(\"<your_table>\", \"<YourScopeColumn>\", schema: \"<your_schema>\")", message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("migrationBuilder.EnableScopeIsolation(\"invoices\", \"TenantId\");")]
    [InlineData("migrationBuilder.EnableScopeIsolation(\"billing.invoices\", \"tenant_id\", schema: \"billing\");")]
    [InlineData("migrationBuilder.EnableScopePartitionIsolation(table: \"links\", column: \"tenant\", schema: \"billing\");")]
    [InlineData("migrationBuilder.ShareAcrossScopes(\"plans\", \"billing\");")]
    [InlineData("_ = LeveeSchema.Shared(\"plans\", \"billing\") + LeveeSchema.Isolation(\"notes\", \"Tenant\");")]
    public async Task A_schema_named_or_left_out_and_a_call_that_takes_no_key_column_are_left_alone(string statement)
    {
        Assert.Empty(await Refused("Adapter", statement));
    }
}
