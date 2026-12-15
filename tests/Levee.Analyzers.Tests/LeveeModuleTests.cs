using Microsoft.CodeAnalysis;

namespace Levee.Analyzers.Tests;

/// <summary>
/// A module of Levee's own, a package declaring <c>[assembly: LeveeModule(...)]</c>: composed by every root that references it,
/// published by the app's context's project, refused where a root composes one with tables apart from it (LEVEE210), and the
/// generator's alone to name (LEVEE020).
/// </summary>
public sealed class LeveeModuleTests
{
    /// <summary>EF's types and Levee.EntityFrameworkCore's, by the names the generator writes them by.</summary>
    private static readonly Lazy<Task<MetadataReference>> Ef = new(async () => (await Probe.CompileAsync("", """
        using System;
        namespace Microsoft.EntityFrameworkCore
        {
            public class ModelBuilder { }
            public class DbContext { protected virtual void OnModelCreating(ModelBuilder modelBuilder) { } }
        }
        namespace Levee.EntityFrameworkCore
        {
            [AttributeUsage(AttributeTargets.Assembly, AllowMultiple = true)] public sealed class LeveeMapsModuleAttribute(Type model) : Attribute { internal Type Model { get; } = model; }
            [AttributeUsage(AttributeTargets.Assembly, AllowMultiple = true)] public sealed class LeveeComposesModuleAttribute(Type module) : Attribute { internal Type Module { get; } = module; }
            public static class LeveePostgresServiceCollectionExtensions
            {
                public static Microsoft.Extensions.DependencyInjection.IServiceCollection AddLeveePostgres<TContext>(this Microsoft.Extensions.DependencyInjection.IServiceCollection services)
                    where TContext : Microsoft.EntityFrameworkCore.DbContext => services;
            }
        }
        """, "Levee.EntityFrameworkCore", GeneratorTests.Di)).Reference());

    private static async Task<Probe.Output> Compile(string role, string assembly, string code, params MetadataReference[] more) =>
        await Probe.CompileAsync(role, "using Levee;\n" + code, assembly, [GeneratorTests.Levee, GeneratorTests.Di, GeneratorTests.Configuration, await Ef.Value, .. more]);

    /// <summary>A package of Levee's own, named as one Levee's core lets derive its modules.</summary>
    private static async Task<MetadataReference> Package(int schema)
    {
        var package = await Compile("", "Levee.Fixtures.Tally", $$"""
            [assembly: LeveeModule(typeof(Levee.Fixtures.Tally.TallyModule), "tally", {{schema}})]
            namespace Levee.Fixtures.Tally;
            public sealed class TallyModule : LeveeModule { }
            """);
        // Built as Levee's packages are, where no analyzer runs: none of the app's rules, LEVEE001's role among them, is asked of it.
        Assert.All(package.Errors, e => Assert.Equal("LEVEE001", e.Id));
        return package.Reference();
    }

    private const string Context = """
        namespace Acme.Adapters;
        public sealed class AcmeDb : Microsoft.EntityFrameworkCore.DbContext { }
        """;

    private const string Root = "namespace Acme.Composition;\ninternal static class Nothing { }";

    [Fact]
    public async Task A_root_composes_each_module_it_references_and_hands_it_to_the_registration()
    {
        var composition = await Compile("Composition", "Acme.Composition", Root, await Package(schema: 0));

        Assert.Empty(composition.Errors);
        var generated = composition.Generated("Levee.Composition.g.cs");
        Assert.Contains("new global::Levee.Fixtures.Tally.TallyModule(),", generated, StringComparison.Ordinal);
        Assert.Contains("global::Levee.LeveeServiceCollectionExtensions.AddLeveeComposition(services, Catalog, configure, configuration, Modules);", generated, StringComparison.Ordinal);
        Assert.Contains("[assembly: global::Levee.LeveeComposedModule(\"tally\", 0)]", generated, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_root_that_references_no_module_composes_none()
    {
        var composition = await Compile("Composition", "Acme.Composition", Root);

        Assert.Empty(composition.Errors);
        var generated = composition.Generated("Levee.Composition.g.cs");
        Assert.Contains("Modules { get; } = new global::Levee.LeveeModule[]\n        {\n        };", generated.Replace("\r\n", "\n", StringComparison.Ordinal), StringComparison.Ordinal);
        Assert.Contains("global::Levee.LeveeServiceCollectionExtensions.AddLevee(services, Catalog, configure);", generated, StringComparison.Ordinal);
        Assert.DoesNotContain("LeveeComposedModule", generated, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_apps_context_project_publishes_each_module_it_references_and_a_root_through_it_is_held()
    {
        var package = await Package(schema: 1);
        var adapters = await Compile("Adapter", "Acme.Adapters", Context, package);
        var composition = await Compile("Composition", "Acme.Composition", Root, package, adapters.Reference());

        Assert.Empty(adapters.Errors);
        Assert.Contains("[assembly: global::Levee.EntityFrameworkCore.LeveeComposesModule(typeof(global::Levee.Fixtures.Tally.TallyModule))]",
            adapters.Generated("Levee.Modules.g.cs"), StringComparison.Ordinal);
        Assert.DoesNotContain("LEVEE210", composition.Ids);
    }

    [Fact]
    public async Task A_root_composing_a_module_with_tables_its_context_project_doesnt_reference_is_refused()
    {
        var package = await Package(schema: 1);
        var adapters = await Compile("Adapter", "Acme.Adapters", Context);
        var composition = await Compile("Composition", "Acme.Composition", Root, package, adapters.Reference());

        var refused = Assert.Single(composition.Errors, d => d.Id == "LEVEE210");
        Assert.StartsWith("Acme.Composition composes Levee's module tally from Levee.Fixtures.Tally, which keeps tables in the app's database",
            refused.GetMessage(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_unit_of_works_context_project_references_each_module_with_tables_the_registration_composes()
    {
        var package = await Package(schema: 1);
        var adapters = await Compile("Adapter", "Acme.Adapters", Context, package);
        var other = await Compile("Adapter", "Acme.Other", "namespace Acme.Other;\npublic sealed class OtherDb : Microsoft.EntityFrameworkCore.DbContext { }");
        static string Registering(string context) => $$"""
            using Levee.EntityFrameworkCore;
            namespace Acme.Composition;
            internal static class Composed
            {
                public static void Add(Microsoft.Extensions.DependencyInjection.IServiceCollection services) => services.AddLeveePostgres<{{context}}>();
            }
            """;

        var elsewhere = await Compile("Composition", "Acme.Composition", Registering("Acme.Other.OtherDb"), package, adapters.Reference(), other.Reference());
        var there = await Compile("Composition", "Acme.Composition", Registering("Acme.Adapters.AcmeDb"), package, adapters.Reference(), other.Reference());

        var refused = Assert.Single(elsewhere.Errors, d => d.Id == "LEVEE210");
        Assert.StartsWith("AddLeveePostgres<OtherDb> makes OtherDb the unit of work, and Levee's module tally",
            refused.GetMessage(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal);
        Assert.DoesNotContain("LEVEE210", there.Ids);
    }

    /// <summary>
    /// Found by the port it provides, never its name: a module of another name providing IInvitations composes the acceptance;
    /// one named invitations that doesn't, or provides a look-alike port of another assembly's, leaves it refused.
    /// </summary>
    [Fact]
    public async Task An_invitations_acceptance_is_composed_with_a_provider_of_invitations_and_refused_without_one()
    {
        static async Task<Probe.Output> Module(string name, string provides, params MetadataReference[] references) => await Compile("", "Levee." + name, $$"""
            [assembly: LeveeModule(typeof(Levee.{{name}}.{{name}}Module), "{{name.ToLowerInvariant()}}", 1{{provides}})]
            namespace Levee.{{name}};
            public sealed class {{name}}Module : LeveeModule { }
            """, references);
        var invitations = await Module("Invitations", ", Provides = [typeof(IInvitations)]");
        var renamed = await Module("Plans", ", Provides = [typeof(IInvitations)]");
        var unmarked = await Module("Invitations", "");
        var impostor = await Compile("", "Levee.Invitations", """
            [assembly: LeveeModule(typeof(Levee.Invitations.InvitationsModule), "invitations", 1, Provides = [typeof(Levee.IInvitations)])]
            namespace Levee { public interface IInvitations { } }
            namespace Levee.Invitations { public sealed class InvitationsModule : LeveeModule { } }
            """);
        var contracts = await Compile("Contracts", "Acme.Contracts", """
            namespace Acme.Contracts;
            [Operation("workspaces.accept", "person", Effects = Effects.Write, Idempotency = Idempotency.Idempotent, Joins = Join.Invited)]
            public sealed record AcceptInvitation(string Workspace) : IOperation<Unit>, IScopedOperation { string IScopedOperation.ScopeKey => Workspace; }
            [Operation("workspaces.create", "person", Effects = Effects.Write, Idempotency = Idempotency.Idempotent, Joins = Join.Found)]
            public sealed record FoundWorkspace(string Workspace) : IOperation<Unit>, IScopedOperation { string IScopedOperation.ScopeKey => Workspace; }
            """);
        async Task<Probe.Output> Composing(Probe.Output module, params MetadataReference[] more) =>
            await Compile("Composition", "Acme.Composition", Root,
                [contracts.Reference(), module.Reference(), (await Compile("Adapter", "Acme.Adapters", Context, module.Reference())).Reference(), .. more]);

        var without = await Compile("Composition", "Acme.Composition", Root, contracts.Reference());

        var refused = Assert.Single(without.Errors, d => d.Id == "LEVEE235");
        Assert.StartsWith("Acme.Composition composes Acme.Contracts.AcceptInvitation, which joins its caller by an invitation (Joins = Join.Invited)",
            refused.GetMessage(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal);
        Assert.DoesNotContain("LEVEE235", (await Composing(invitations)).Ids);
        Assert.DoesNotContain("LEVEE235", (await Composing(renamed)).Ids);
        Assert.Contains("LEVEE235", (await Composing(unmarked)).Ids);
        Assert.Contains("LEVEE235", (await Composing(impostor)).Ids);
    }

    [Fact]
    public async Task A_module_without_tables_may_be_composed_from_the_root_alone()
    {
        var composition = await Compile("Composition", "Acme.Composition", Root, await Package(schema: 0), (await Compile("Adapter", "Acme.Adapters", Context)).Reference());

        Assert.DoesNotContain("LEVEE210", composition.Ids);
    }

    [Theory]
    [InlineData("[assembly: LeveeModule(typeof(Acme.Composition.Nothing), \"acme\")]\n" + Root)]
    [InlineData("[assembly: LeveeComposedModule(\"tally\", 1)]\n" + Root)]
    [InlineData("namespace Acme.Composition;\ninternal static class Made { public static LeveeModule Tally() => new Levee.Fixtures.Tally.TallyModule(); }")]
    [InlineData("""
        namespace Acme.Composition;
        internal static class Composed
        {
            public static void Add(Microsoft.Extensions.DependencyInjection.IServiceCollection services) =>
                services.AddLeveeComposition(Levee.Generated.LeveeComposition.Catalog, null, null, Levee.Generated.LeveeComposition.Modules);
        }
        """)]
    public async Task A_module_or_its_composition_written_by_hand_is_the_generators(string code)
    {
        var composition = await Compile("Composition", "Acme.Composition", code, await Package(schema: 0));

        Assert.Contains("LEVEE020", composition.Ids);
    }
}
