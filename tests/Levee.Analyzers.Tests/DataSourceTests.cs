using System.Globalization;

namespace Levee.Analyzers.Tests;

/// <summary>
/// The database is reached through LeveeDataSource (LEVEE040): Npgsql handed a connection string by hand, where the app
/// composes or connects, holds nothing to verified TLS.
/// </summary>
public sealed class DataSourceTests
{
    private const string Npgsql = """
        namespace System.Data.Common
        {
            public abstract class DbConnection { }
            public abstract class DbDataSource { }
        }
        namespace Npgsql
        {
            public sealed class NpgsqlConnection : System.Data.Common.DbConnection { public NpgsqlConnection(string s) { } }
            public sealed class NpgsqlDataSource : System.Data.Common.DbDataSource { public static NpgsqlDataSource Create(string connectionString) => null!; }
            public sealed class NpgsqlDataSourceBuilder { public NpgsqlDataSourceBuilder(string? connectionString = null) { } public NpgsqlDataSource Build() => null!; }
        }
        namespace Microsoft.EntityFrameworkCore
        {
            public class DbContextOptionsBuilder { }
            public static class NpgsqlDbContextOptionsBuilderExtensions
            {
                public static DbContextOptionsBuilder UseNpgsql(this DbContextOptionsBuilder builder, string? connectionString) => builder;
                public static DbContextOptionsBuilder UseNpgsql(this DbContextOptionsBuilder builder, System.Data.Common.DbDataSource dataSource) => builder;
            }
            namespace Design { public interface IDesignTimeDbContextFactory<T> { T CreateDbContext(string[] args); } }
        }
        namespace Microsoft.Extensions.DependencyInjection
        {
            public interface IServiceCollection { }
            public static class NpgsqlServiceCollectionExtensions { public static IServiceCollection AddNpgsqlDataSource(this IServiceCollection services, string connectionString) => services; }
        }
        namespace Levee.EntityFrameworkCore { public static class LeveeDataSource { public static Npgsql.NpgsqlDataSource Create(object configuration, object environment, string login) => null!; } }
        """;

    private static async Task<IReadOnlyList<string>> Refused(string role, string statement, string type = "public static class Store", string members = "")
    {
        var output = await Probe.CompileAsync(new Probe.Settings(role, Exe: role == "Tool"), $$"""
            using System;
            using Levee;
            using Microsoft.EntityFrameworkCore;
            using Microsoft.Extensions.DependencyInjection;
            {{Npgsql}}
            {{type}} { {{members}} public static void Go(DbContextOptionsBuilder options, IServiceCollection services, string connectionString) { {{statement}} } public static void Main() { } }
            """, "App", GeneratorTests.Levee);
        return [.. output.Errors.Where(e => e.Id == "LEVEE040").Select(e => e.GetMessage(CultureInfo.InvariantCulture))];
    }

    [Theory]
    [InlineData("Host", "Npgsql.NpgsqlDataSource.Create(connectionString);", "NpgsqlDataSource.Create")]
    [InlineData("Composition", "new Npgsql.NpgsqlDataSourceBuilder(connectionString).Build();", "new NpgsqlDataSourceBuilder")]
    [InlineData("Adapter", "options.UseNpgsql(connectionString);", "UseNpgsql(connectionString)")]
    [InlineData("Infrastructure", "services.AddNpgsqlDataSource(connectionString);", "AddNpgsqlDataSource")]
    [InlineData("Tool", "_ = new Npgsql.NpgsqlConnection(connectionString);", "new NpgsqlConnection")]
    [InlineData("Tool", "options.UseNpgsql(connectionString);", "UseNpgsql(connectionString)")]
    public async Task A_connection_string_handed_to_Npgsql_where_the_app_composes_or_connects_is_refused(string role, string statement, string made)
    {
        var message = Assert.Single(await Refused(role, statement));

        Assert.StartsWith($"{made} connects to the database from a connection string of its own, so nothing holds it to verified TLS", message, StringComparison.Ordinal);
        Assert.Contains(role == "Tool" ? "LeveeDataSource.Create(builder.Configuration, builder.Environment, \"owner\")" : "LeveeDataSource.Create(<YourConfiguration>, <YourEnvironment>, \"<YourLogin>\")",
            message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Host", "options.UseNpgsql(Levee.EntityFrameworkCore.LeveeDataSource.Create(null!, null!, \"app\"));")]
    [InlineData("Composition", "services.ToString();")]
    // A Host's own connection is LEVEE018's, not this rule's.
    [InlineData("Host", "_ = new Npgsql.NpgsqlConnection(connectionString);")]
    // Below where the app composes: a port's adapter types, the core, a test's own database.
    [InlineData("Application", "Npgsql.NpgsqlDataSource.Create(connectionString);")]
    [InlineData("PipelineTest", "Npgsql.NpgsqlDataSource.Create(connectionString);")]
    public async Task LeveeDataSource_and_whats_outside_the_rule_pass(string role, string statement) =>
        Assert.Empty(await Refused(role, statement));

    /// <summary>dotnet ef calls it to build migrations, by reflection, and never connects with what it's given.</summary>
    [Fact]
    public async Task EFs_design_time_factory_is_left_out() =>
        Assert.Empty(await Refused("Adapter", "options.UseNpgsql(\"Host=localhost\");",
            "public sealed class Store : Microsoft.EntityFrameworkCore.Design.IDesignTimeDbContextFactory<object>", "public object CreateDbContext(string[] args) => null!;"));
}
