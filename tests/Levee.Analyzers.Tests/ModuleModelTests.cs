using Microsoft.CodeAnalysis;

namespace Levee.Analyzers.Tests;

/// <summary>
/// A module's model, declared in its Adapters (LEVEE185), mapped by the app's context whose project references them
/// (LEVEE186, LEVEE002), and wherever the app composes, mapped by the context it makes the unit of work (LEVEE186).
/// </summary>
public sealed class ModuleModelTests
{
    /// <summary>EF's types and Levee.EntityFrameworkCore's, by the names the rules read them by.</summary>
    private static readonly Lazy<Task<MetadataReference>> Ef = new(async () => (await Probe.CompileAsync("", """
        using System;
        using Microsoft.Extensions.DependencyInjection;
        namespace Microsoft.EntityFrameworkCore
        {
            public class ModelBuilder { }
            public class DbContext { protected virtual void OnModelCreating(ModelBuilder modelBuilder) { } }
        }
        namespace Levee.EntityFrameworkCore
        {
            [AttributeUsage(AttributeTargets.Method)] public sealed class ModuleModelAttribute : Attribute { }
            [AttributeUsage(AttributeTargets.Assembly, AllowMultiple = true)] public sealed class LeveeModuleModelAttribute(Type model) : Attribute { public Type Model { get; } = model; }
            [AttributeUsage(AttributeTargets.Assembly, AllowMultiple = true)] public sealed class LeveeMapsModuleAttribute(Type model) : Attribute { public Type Model { get; } = model; }
            [AttributeUsage(AttributeTargets.Class)] public sealed class SeparateContextAttribute(string library) : Attribute { public string Library { get; } = library; }
            public static class LeveePostgresServiceCollectionExtensions
            {
                public static IServiceCollection AddLeveePostgres<TContext>(this IServiceCollection services) where TContext : Microsoft.EntityFrameworkCore.DbContext => services;
            }
        }
        """, "Levee.EntityFrameworkCore", GeneratorTests.Di)).Reference());

    internal static async Task<Probe.Output> Compile(string role, string assembly, string code, params MetadataReference[] more) =>
        await Probe.CompileAsync(role, "using Levee;\nusing Levee.EntityFrameworkCore;\nusing Microsoft.EntityFrameworkCore;\n" + code, assembly,
            [GeneratorTests.Levee, GeneratorTests.Di, GeneratorTests.Configuration, await Ef.Value, .. more]);

    private const string Mapping = """
        namespace Shop.Billing.Adapters;
        internal static class BillingModel
        {
            [ModuleModel]
            internal static void Map(ModelBuilder modelBuilder) { }
        }
        """;

    internal static async Task<MetadataReference> Module(string assembly = "Shop.Billing.Adapters")
    {
        var module = await Compile("Adapter", assembly, Mapping);
        Assert.Empty(module.Errors);
        return module.Reference();
    }

    private const string Context = """
        namespace Shop.Adapters;
        public sealed class ShopDb : DbContext
        {
            protected override void OnModelCreating(ModelBuilder modelBuilder) => modelBuilder.MapModules();
        }
        """;

    [Fact]
    public async Task A_modules_model_is_published_for_the_apps_context_and_mapped_where_its_project_references_it()
    {
        var module = await Compile("Adapter", "Shop.Billing.Adapters", Mapping);
        var app = await Compile("Adapter", "Shop.Adapters", Context, module.Reference());

        Assert.Empty(module.Errors);
        Assert.Contains("[assembly: global::Levee.EntityFrameworkCore.LeveeModuleModel(typeof(global::Levee.Generated.LeveeModule_Shop_Billing_Adapters_",
            module.Generated("Levee.Modules.g.cs"), StringComparison.Ordinal);
        Assert.Contains("global::Shop.Billing.Adapters.BillingModel.Map(modelBuilder);", module.Generated("Levee.Modules.g.cs"), StringComparison.Ordinal);
        // LEVEE002 accepts the reference: it's for the module's model, which the context maps.
        Assert.Empty(app.Errors);
        Assert.Contains("[assembly: global::Levee.EntityFrameworkCore.LeveeMapsModule(typeof(global::Levee.Generated.LeveeModule_Shop_Billing_Adapters_",
            app.Generated("Levee.Modules.g.cs"), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("internal static class M { [ModuleModel] internal static void Map(ModelBuilder modelBuilder) { } }", false)]
    [InlineData("internal static class M { [ModuleModel] internal static ModelBuilder Map(ModelBuilder modelBuilder) => modelBuilder; }", false)]
    [InlineData("public static class M { [ModuleModel] public static void Map(ModelBuilder modelBuilder) { } }", true)]
    [InlineData("internal sealed class M { [ModuleModel] internal void Map(ModelBuilder modelBuilder) { } }", true)]
    [InlineData("internal static class M { [ModuleModel] internal static void Map<T>(ModelBuilder modelBuilder) { } }", true)]
    [InlineData("internal static class M { [ModuleModel] internal static void Map(ModelBuilder modelBuilder, int other) { } }", true)]
    [InlineData("internal static class M { [ModuleModel] internal static void Map(ref ModelBuilder modelBuilder) { } }", true)]
    [InlineData("internal static class M { [ModuleModel] internal static int Map(ModelBuilder modelBuilder) => 0; }", true)]
    [InlineData("internal static class O { private static class M { [ModuleModel] internal static void Map(ModelBuilder modelBuilder) { } } }", true)]
    [InlineData("file static class M { [ModuleModel] internal static void Map(ModelBuilder modelBuilder) { } }", true)]
    public async Task A_modules_model_is_internal_static_and_takes_the_ModelBuilder(string declaration, bool refused)
    {
        var output = await Compile("Adapter", "Shop.Billing.Adapters", "namespace Shop.Billing.Adapters;\n" + declaration);

        Assert.DoesNotContain(output.Errors, e => e.Id.StartsWith("CS", StringComparison.Ordinal));
        Assert.Equal(refused, output.Ids.Contains("LEVEE185"));
    }

    [Theory]
    [InlineData("Application")]
    [InlineData("Composition")]
    public async Task A_modules_model_outside_an_Adapter_project_is_refused(string role)
    {
        var output = await Compile(role, "Shop.Billing." + role, Mapping.Replace("Shop.Billing.Adapters", "Shop.Billing", StringComparison.Ordinal));

        var error = Assert.Single(output.Errors, e => e.Id == "LEVEE185");
        Assert.Contains($"BillingModel.Map is marked [ModuleModel], but it's in a {role} project", error.GetMessage(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_Adapter_referencing_another_that_publishes_no_model_is_still_refused()
    {
        var other = await Compile("Adapter", "Shop.Stripe.Adapters", "namespace Shop.Stripe.Adapters;\ninternal static class Nothing { }");

        var app = await Compile("Adapter", "Shop.Adapters", "namespace Shop.Adapters;\npublic sealed class ShopDb : DbContext { }", other.Reference());

        Assert.Contains("LEVEE002", app.Ids);
    }

    [Theory]
    [InlineData("protected override void OnModelCreating(ModelBuilder modelBuilder) => modelBuilder.MapModules();", false)]
    [InlineData("protected override void OnModelCreating(ModelBuilder modelBuilder) { }", true)]
    [InlineData("", true)]
    [InlineData("protected override void OnModelCreating(ModelBuilder modelBuilder) => Other(new ModelBuilder());\nprivate static void Other(ModelBuilder m) => m.MapModules();", true)]
    [InlineData("protected override void OnModelCreating(ModelBuilder modelBuilder) => new ModelBuilder().MapModules();", true)]
    [InlineData("public static bool Mapped;\nprotected override void OnModelCreating(ModelBuilder modelBuilder) { if (Mapped) { modelBuilder.MapModules(); } }", true)]
    [InlineData("protected override void OnModelCreating(ModelBuilder modelBuilder) { System.Action map = () => modelBuilder.MapModules(); }", true)]
    [InlineData("protected override void OnModelCreating(ModelBuilder modelBuilder) { base.OnModelCreating(modelBuilder); modelBuilder.MapModules(); }", false)]
    public async Task The_apps_context_maps_the_module_on_the_ModelBuilder_its_OnModelCreating_is_given(string body, bool refused)
    {
        var output = await Compile("Adapter", "Shop.Adapters", $"namespace Shop.Adapters;\npublic sealed class ShopDb : DbContext\n{{\n{body}\n}}", await Module());

        Assert.DoesNotContain(output.Errors, e => e.Id.StartsWith("CS", StringComparison.Ordinal));
        Assert.Equal(refused, output.Ids.Contains("LEVEE186"));
        if (refused)
        {
            Assert.Contains("Shop.Adapters references Shop.Billing.Adapters, a module's Adapters, and ShopDb doesn't map its model",
                Assert.Single(output.Errors, e => e.Id == "LEVEE186").GetMessage(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task A_context_inheriting_its_mapping_and_a_librarys_separate_store_need_no_call_of_their_own()
    {
        var output = await Compile("Adapter", "Shop.Adapters", """
            namespace Shop.Adapters;
            public abstract class ShopModel : DbContext
            {
                protected override void OnModelCreating(ModelBuilder modelBuilder) => modelBuilder.MapModules();
            }
            public sealed class ShopDb : ShopModel { }
            [SeparateContext("OpenIddict")]
            public sealed class IdentityDb : DbContext { }
            """, await Module());

        Assert.Empty(output.Errors);
    }

    [Fact]
    public async Task A_module_referenced_by_an_Adapter_with_no_context_is_mapped_by_none_where_the_app_composes()
    {
        var module = await Module();
        var stripe = await Compile("Adapter", "Shop.Stripe.Adapters", "namespace Shop.Stripe.Adapters;\ninternal static class Nothing { }", module);
        var app = await Compile("Adapter", "Shop.Adapters", """
            using Microsoft.Extensions.DependencyInjection;
            namespace Shop.Adapters;
            public sealed class ShopDb : DbContext { }
            public static class ShopStore
            {
                public static IServiceCollection AddShopStore(this IServiceCollection services) => services.AddLeveePostgres<ShopDb>();
            }
            """);
        Assert.Empty(stripe.Errors);
        Assert.DoesNotContain(stripe.Compilation.SyntaxTrees, t => t.FilePath.EndsWith("Levee.Modules.g.cs", StringComparison.Ordinal));
        Assert.Empty(app.Errors);

        var composition = await Compile("Composition", "Shop.Composition", "namespace Shop.Composition;\ninternal static class Nothing { }", app.Reference(), stripe.Reference(), module);

        Assert.Contains(composition.Errors, e => e.Id == "LEVEE186" && e.GetMessage(System.Globalization.CultureInfo.InvariantCulture)
            .StartsWith("Shop.Composition composes Shop.Billing.Adapters, a module's Adapters, and no context it composes maps", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_modules_Adapters_mapping_another_modules_with_a_context_of_its_own_compiles()
    {
        var output = await Compile("Adapter", "Shop.Ledger.Adapters", Mapping.Replace("Shop.Billing.Adapters", "Shop.Ledger.Adapters", StringComparison.Ordinal) + """

            public sealed class LedgerDb : DbContext
            {
                protected override void OnModelCreating(ModelBuilder modelBuilder) => modelBuilder.MapModules();
            }
            """, await Module());

        Assert.Empty(output.Errors);
    }

    [Fact]
    public async Task The_apps_Adapters_name_nothing_of_the_modules()
    {
        var module = await Compile("Adapter", "Shop.Billing.Adapters", Mapping + "\npublic static class Helper { public static int Answer => 1; }");

        var app = await Compile("Adapter", "Shop.Adapters", Context.Replace("modelBuilder.MapModules();", "modelBuilder.MapModules();\n    public static int Leak => Shop.Billing.Adapters.Helper.Answer;",
            StringComparison.Ordinal), module.Reference());

        Assert.Contains(app.Errors, e => e.Id == "LEVEE002"
            && e.GetMessage(System.Globalization.CultureInfo.InvariantCulture).StartsWith("Helper is Shop.Billing.Adapters's, another Adapter project", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("modelBuilder.MapModules(); global::Levee.Generated.{0}.Map(modelBuilder);")]
    [InlineData("modelBuilder.MapModules(); System.Action<ModelBuilder> map = global::Levee.Generated.{0}.Map;")]
    public async Task The_modules_published_mapping_is_called_by_its_generated_MapModules_alone(string body)
    {
        var module = await Compile("Adapter", "Shop.Billing.Adapters", Mapping);
        var bridge = Bridge(module);
        var output = await Compile("Adapter", "Shop.Adapters", Context.Replace("=> modelBuilder.MapModules();", "{ " + string.Format(System.Globalization.CultureInfo.InvariantCulture, body, bridge) + " }",
            StringComparison.Ordinal), module.Reference());

        Assert.Contains("LEVEE020", output.Ids);
    }

    /// <summary>The published mapping's type, as the module's generated output names it.</summary>
    private static string Bridge(Probe.Output module) =>
        System.Text.RegularExpressions.Regex.Match(module.Generated("Levee.Modules.g.cs"), @"public static class (LeveeModule_\w+)").Groups[1].Value;

    [Fact]
    public async Task A_modules_published_model_written_by_hand_is_refused()
    {
        var output = await Compile("Adapter", "Shop.Billing.Adapters", "[assembly: LeveeModuleModel(typeof(object))]\nnamespace Shop.Billing.Adapters;\ninternal static class Nothing { }");

        Assert.Contains("LEVEE020", output.Ids);
    }

    [Fact]
    public async Task Assemblies_whose_names_differ_by_their_punctuation_publish_distinct_mappings() =>
        Assert.NotEqual(Bridge(await Compile("Adapter", "A.B", Mapping)), Bridge(await Compile("Adapter", "A_B", Mapping)));

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task The_unit_of_work_AddLeveePostgres_makes_maps_every_module_the_project_composes(bool mapped, bool refused)
    {
        var module = await Module();
        var app = mapped
            ? await Compile("Adapter", "Shop.Adapters", Context, module)
            : await Compile("Adapter", "Shop.Adapters", "namespace Shop.Adapters;\npublic sealed class ShopDb : DbContext { }");
        Assert.Empty(app.Errors);

        var composition = await Compile("Composition", "Shop.Composition", """
            using Microsoft.Extensions.DependencyInjection;
            namespace Shop.Composition;
            public static class ShopComposition
            {
                public static IServiceCollection AddShop(this IServiceCollection services) => services.AddLeveePostgres<Shop.Adapters.ShopDb>();
            }
            """, app.Reference(), module);

        Assert.Equal(refused, composition.Ids.Contains("LEVEE186"));
        if (refused)
        {
            var messages = composition.Errors.Where(e => e.Id == "LEVEE186").Select(e => e.GetMessage(System.Globalization.CultureInfo.InvariantCulture)).ToList();
            Assert.Contains(messages, m => m.StartsWith("AddLeveePostgres<ShopDb> makes ShopDb the unit of work, and Shop.Billing.Adapters", StringComparison.Ordinal));
            Assert.Contains(messages, m => m.StartsWith("Shop.Composition composes Shop.Billing.Adapters, a module's Adapters, and no context it composes maps", StringComparison.Ordinal));
        }
    }
}
