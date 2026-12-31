// The scaffolding dotnet ef runs, driven here through EF's and Npgsql's own design-time types to prove what it writes.
#pragma warning disable EF1001

using System.Reflection;
using System.Runtime.Loader;
using Levee.EntityFrameworkCore;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Microsoft.EntityFrameworkCore.Design.Internal;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.EntityFrameworkCore.Metadata.Conventions;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Design;
using Microsoft.EntityFrameworkCore.Migrations.Operations;
using Microsoft.Extensions.DependencyInjection;
using NodaTime;
using Npgsql.EntityFrameworkCore.PostgreSQL.Design.Internal;
using Pgvector;

namespace Levee.IntegrationTests;

public sealed class ScaffoldedPerson
{
    public Guid Id { get; set; }

    public string Tenant { get; set; } = "";

    public string? Account { get; set; }

    public string? Holder { get; set; }

    public string Name { get; set; } = "";

    public string? Email { get; set; }

    public string? Nick { get; set; }

    public int Year { get; set; }
}

public sealed class ScaffoldedReading
{
    public Guid Id { get; set; }

    public string Tenant { get; set; } = "";

    public string Name { get; set; } = "";

    public Vector Embedding { get; set; } = new(new float[] { 1, 2, 3 });

    public Instant At { get; set; }
}

public abstract class ScaffoldedPet
{
    public Guid Id { get; set; }

    public string Tenant { get; set; } = "";
}

public sealed class ScaffoldedDog : ScaffoldedPet;

public sealed class ScaffoldedCat : ScaffoldedPet;

/// <summary>A model shaped per test, cached by its shape's name: what a context is before a change, and after it.</summary>
public sealed class ScaffoldedDb(DbContextOptions<ScaffoldedDb> options, ScaffoldShape shape) : DbContext(options)
{
    public ScaffoldShape Shape { get; } = shape;

    public static ScaffoldedDb Of(ScaffoldShape shape) =>
        new(new DbContextOptionsBuilder<ScaffoldedDb>()
            .UseNpgsql("Host=localhost", o => o.UseVector().UseNodaTime())
            .ReplaceService<IModelCacheKeyFactory, ShapeKeys>()
            .Options, shape);

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        configurationBuilder.AddLeveeConventions();
        if (Shape.Snake)
        {
            configurationBuilder.Conventions.Add(_ => new SnakeColumns());
        }
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder) => Shape.Map(modelBuilder);

    private sealed class ShapeKeys : IModelCacheKeyFactory
    {
        public object Create(DbContext context, bool designTime) => (context.GetType(), ((ScaffoldedDb)context).Shape.Name, designTime);
    }

    /// <summary>An app's own naming convention: every column snake-cased as the model is finalized.</summary>
    private sealed class SnakeColumns : IModelFinalizingConvention
    {
        public void ProcessModelFinalizing(IConventionModelBuilder modelBuilder, IConventionContext<IConventionModelBuilder> context)
        {
            foreach (var property in modelBuilder.Metadata.GetEntityTypes().Where(e => e.ClrType != typeof(LeveeAuditRecord)).SelectMany(e => e.GetDeclaredProperties()))
            {
                property.Builder.HasColumnName(string.Concat(property.Name.Select((c, i) => i > 0 && char.IsUpper(c) ? $"_{char.ToLowerInvariant(c)}" : $"{char.ToLowerInvariant(c)}")));
            }
        }
    }
}

public sealed record ScaffoldShape(string Name, Action<ModelBuilder> Map, bool Snake = false);

/// <summary>
/// <c>dotnet ef migrations add</c>'s scaffolding, in-process with no database, on the design-time services as EF composes them
/// (the context's, the referenced ones, the provider's, EF's own, the app's): the snapshot before is generated, compiled and
/// read back as EF reads one, and the migration toward the model after is written by EF's own C# generator.
/// </summary>
public sealed class SearchMigrationScaffoldTests
{
    private const string Line = "migrationBuilder.EnableDeclaredSearch(TargetModel);";

    private static ScaffoldShape People(string name, Action<EntityTypeBuilder<ScaffoldedPerson>>? more = null, string schema = "public", bool isolated = true, bool snake = false) =>
        new(name, b =>
        {
            b.AddLeveeAudit(schema);
            b.Entity<ScaffoldedPerson>(e =>
            {
                e.ToTable("people");
                e.HasKey(p => p.Id);
                if (isolated)
                {
                    e.HasScopeIsolation(p => p.Tenant);
                }
                more?.Invoke(e);
            });
        }, snake);

    /// <summary>The people, beside an unsearched table two entities of a hierarchy map, each declaring its isolation.</summary>
    private static ScaffoldShape Pets(string name, Action<EntityTypeBuilder<ScaffoldedPerson>>? more) =>
        new(name, b =>
        {
            People(name, more).Map(b);
            b.Entity<ScaffoldedPet>(e =>
            {
                e.ToTable("pets");
                e.HasKey(p => p.Id);
            });
            b.Entity<ScaffoldedDog>().HasScopeIsolation(d => d.Tenant);
            b.Entity<ScaffoldedCat>().HasScopeIsolation(c => c.Tenant);
        });

    private static ScaffoldShape Audit(string name, string schema = "public") => new(name, b => b.AddLeveeAudit(schema));

    private static void Named(EntityTypeBuilder<ScaffoldedPerson> e) => e.HasSearch(s => s.Words(p => p.Name));

    public static TheoryData<string, ScaffoldShape, ScaffoldShape, bool> Changes => new()
    {
        { "added to a table", People("plain"), People("named", Named), true },
        { "unchanged", People("named", Named), People("named", Named), false },
        { "a field added", People("named", Named), People("named+nick", e => e.HasSearch(s => s.Words(p => p.Name, p => p.Nick))), true },
        { "a kind changed", People("email", e => e.HasSearch(s => s.Words(p => p.Name).Email(p => p.Email))),
            People("code", e => e.HasSearch(s => s.Words(p => p.Name).Code(p => p.Email))), true },
        { "an email's name made words", People("email", e => e.HasSearch(s => s.Words(p => p.Name).Email(p => p.Email))),
            People("email name", e => e.HasSearch(s => s.Words(p => p.Name).Email(p => p.Email, nameAsWords: true))), true },
        { "an email's name said not to be words", People("email", e => e.HasSearch(s => s.Words(p => p.Name).Email(p => p.Email))),
            People("email name off", e => e.HasSearch(s => s.Words(p => p.Name).Email(p => p.Email, nameAsWords: false))), false },
        { "its typos changed", People("named", Named), People("strict", e => e.HasSearch(s => s.Words(p => p.Name).Typos(SearchTypos.None))), true },
        { "removed", People("named", Named), People("plain", null), true },
        { "its table dropped", People("named", Named), Audit("audit"), true },
        { "the key renamed", People("named", Named), People("named, id", e => { Named(e); e.Property(p => p.Id).HasColumnName("id"); }), true },
        { "the key retyped", People("named", Named), People("named, text id", e => { Named(e); e.Property(p => p.Id).HasConversion<string>(); }), true },
        { "a field renamed", People("named", Named), People("named, full_name", e => { Named(e); e.Property(p => p.Name).HasColumnName("full_name"); }), true },
        { "a field retyped", People("year", e => e.HasSearch(s => s.Words(p => p.Year))),
            People("year as text", e => { e.HasSearch(s => s.Words(p => p.Year)); e.Property(p => p.Year).HasConversion<string>(); }), true },
        { "a field widened", People("named 40", e => { Named(e); e.Property(p => p.Name).HasMaxLength(40); }),
            People("named 80", e => { Named(e); e.Property(p => p.Name).HasMaxLength(80); }), false },
        { "a key spelled another way", People("named, varchar id", e => { Named(e); e.Property(p => p.Id).HasConversion<string>().HasColumnType("varchar(64)"); }),
            People("named, character varying id", e => { Named(e); e.Property(p => p.Id).HasConversion<string>().HasColumnType("character varying(64)"); }), false },
        { "a key's length changed", People("named, varchar id", e => { Named(e); e.Property(p => p.Id).HasConversion<string>().HasColumnType("varchar(64)"); }),
            People("named, varchar 80 id", e => { Named(e); e.Property(p => p.Id).HasConversion<string>().HasColumnType("varchar(80)"); }), true },
        { "another column added", People("named, no nick", e => { Named(e); e.Ignore(p => p.Nick); }), People("named", Named), false },
        { "its scope made nullable", People("named", Named), People("named, nullable tenant", e => { Named(e); e.Property(p => p.Tenant).IsRequired(false); }), true },
        { "its scope widened", People("named, scope 40", e => { Named(e); e.Property(p => p.Tenant).HasMaxLength(40); }),
            People("named, scope 80", e => { Named(e); e.Property(p => p.Tenant).HasMaxLength(80); }), false },
        { "its scope spelled in capitals", People("named", Named), People("named, TEXT tenant", e => { Named(e); e.Property(p => p.Tenant).HasColumnType("TEXT"); }), false },
        { "beside a hierarchy declaring its isolation on each type", Pets("pets", null), Pets("pets, named", Named), true },
        { "its scope switched", People("named", Named), People("named by account", e => { Named(e); e.HasScopeIsolation(p => p.Account!); }), true },
        { "Levee's schema moved", People("named", Named), People("named in levee", Named, schema: "levee"), true },
        { "Levee's schema moved, nothing searched", People("plain"), People("plain in levee", null, schema: "levee"), false },
        { "a naming convention's, unchanged", People("snake", Named, snake: true), People("snake", Named, snake: true), false },
        { "a naming convention's, a field added", People("snake", Named, snake: true),
            People("snake+nick", e => e.HasSearch(s => s.Words(p => p.Name, p => p.Nick)), snake: true), true },
        { "a context with no search", Audit("audit"), People("plain"), false },
    };

    [Theory]
    [MemberData(nameof(Changes))]
    public void The_line_is_written_into_Up_where_what_a_search_installs_changed_and_never_into_Down(string change, ScaffoldShape before, ScaffoldShape after, bool written)
    {
        var migration = Scaffold(before, after);

        Assert.True(written == migration.Up.Contains("EnableDeclaredSearch", StringComparison.Ordinal), $"{change}:\n{migration.Code}");
        Assert.DoesNotContain("EnableDeclaredSearch", migration.Down, StringComparison.Ordinal);
        if (written)
        {
            Assert.Single(migration.UpOperations.OfType<DeclaredSearchOperation>());
            Assert.IsType<DeclaredSearchOperation>(migration.UpOperations[^1]);
            Assert.Contains("using Levee.EntityFrameworkCore;", migration.Code, StringComparison.Ordinal);
            migration.Compiles();
        }
    }

    [Fact]
    public void A_search_added_to_an_existing_table_is_the_migrations_one_line_and_runs_as_written()
    {
        var migration = Scaffold(People("plain"), People("named", Named));

        Assert.Equal(Line + " // each table's search as its mapping declared it when this was written", migration.Up.Trim());
        // Its TargetModel is the Designer's, and the line installs the search it declares.
        Assert.Contains(migration.Compiles().UpOperations.OfType<SqlOperation>(), o => o.Sql.Contains("public.levee_search_install(", StringComparison.Ordinal));
    }

    [Fact]
    public void A_new_searched_table_is_written_before_the_line_and_its_isolation_is_named_above_it()
    {
        var declared = Scaffold(Audit("audit"), People("named", Named));
        var handWritten = Scaffold(Audit("audit"), People("named, isolated by hand", Named, isolated: false));

        Assert.IsType<CreateTableOperation>(Assert.Single(declared.UpOperations, o => o is not DeclaredSearchOperation));
        Assert.Contains("// people is searched and made here: its isolation goes above this line (migrationBuilder.EnableDeclaredIsolation(TargetModel)).\n            " + Line,
            declared.Up, StringComparison.Ordinal);
        Assert.True(declared.Up.IndexOf("CreateTable(", StringComparison.Ordinal) < declared.Up.IndexOf(Line, StringComparison.Ordinal));
        Assert.Contains("""
            // people is searched and made here: its isolation goes above this line (migrationBuilder.EnableScopeIsolation("people", "<YourScopeColumn>")).
            """, handWritten.Up, StringComparison.Ordinal);
        declared.Compiles();
        handWritten.Compiles();
    }

    [Fact]
    public void A_scope_switched_on_a_searched_table_names_its_isolation_above_the_line()
    {
        var migration = Scaffold(People("named", Named), People("named by account", e => { Named(e); e.HasScopeIsolation(p => p.Account!); }));

        Assert.Contains("// people is searched and its isolation changed here: its isolation goes above this line (migrationBuilder.EnableDeclaredIsolation(TargetModel)).",
            migration.Up, StringComparison.Ordinal);
    }

    [Fact]
    public void A_table_held_by_holder_is_named_as_one_a_search_refuses()
    {
        var migration = Scaffold(Audit("audit"), People("named, held", e => { Named(e); e.HasScopeHolderIsolation(p => p.Holder); }));

        Assert.Contains("// people is searched and held by holder (HasScopeHolderIsolation), which a search doesn't hold yet: the migration refuses it.",
            migration.Up, StringComparison.Ordinal);
    }

    [Fact]
    public void Levees_schema_is_passed_where_it_isnt_public()
    {
        var migration = Scaffold(Audit("audit in levee", "levee"), People("named in levee", Named, schema: "levee"));

        Assert.Contains("(migrationBuilder.EnableDeclaredIsolation(TargetModel, schema: \"levee\")).", migration.Up, StringComparison.Ordinal);
        Assert.Contains("migrationBuilder.EnableDeclaredSearch(TargetModel, schema: \"levee\");", migration.Up, StringComparison.Ordinal);
        Assert.Contains(migration.Compiles().UpOperations.OfType<SqlOperation>(), o => o.Sql.Contains("levee.levee_search_install(", StringComparison.Ordinal));
    }

    [Fact]
    public void Seed_rows_of_a_searched_table_go_in_before_the_line()
    {
        var migration = Scaffold(People("no nick", e => e.Ignore(p => p.Nick)),
            People("named, seeded", e => { Named(e); e.Ignore(p => p.Nick); e.HasData(new ScaffoldedPerson { Id = new Guid("0193b1a4-0000-7000-8000-000000000001"), Tenant = "acme", Name = "Seeded" }); }));

        Assert.IsType<InsertDataOperation>(migration.UpOperations[^2]);
        Assert.IsType<DeclaredSearchOperation>(migration.UpOperations[^1]);
        Assert.True(migration.Up.IndexOf("InsertData(", StringComparison.Ordinal) < migration.Up.IndexOf(Line, StringComparison.Ordinal));
    }

    /// <summary>Another package's design-time services, and the app's own, each registered where EF composes it.</summary>
    public static TheoryData<string> Compositions => ["Levee's first", "Levee's last"];

    [Theory]
    [MemberData(nameof(Compositions))]
    public void Pgvectors_NodaTimes_and_the_apps_own_design_time_services_compose_with_Levees(string order)
    {
        IDesignTimeServices[] plugins = [Referenced("Pgvector.EntityFrameworkCore.VectorDesignTimeServices, Pgvector.EntityFrameworkCore"),
            Referenced("Npgsql.EntityFrameworkCore.PostgreSQL.Design.Internal.NpgsqlNodaTimeDesignTimeServices, Npgsql.EntityFrameworkCore.PostgreSQL.NodaTime")];
        IDesignTimeServices[] referenced = order == "Levee's first" ? [new LeveeDesignTimeServices(), .. plugins] : [.. plugins, new LeveeDesignTimeServices()];
        var readings = new ScaffoldShape("readings", b =>
        {
            b.AddLeveeAudit();
            b.Entity<ScaffoldedReading>(e =>
            {
                e.ToTable("readings");
                e.HasKey(r => r.Id);
                e.HasScopeIsolation(r => r.Tenant);
                e.Property(r => r.Embedding).HasColumnType("vector(3)");
                e.HasSearch(s => s.Words(r => r.Name));
            });
        });

        var migration = Scaffold(Audit("audit"), readings, context => Services(context, referenced, new AppsOwnServices()));

        Assert.Contains("using NodaTime;", migration.Code, StringComparison.Ordinal);
        Assert.Contains("using Pgvector;", migration.Code, StringComparison.Ordinal);
        Assert.Contains("type: \"vector(3)\"", migration.Up, StringComparison.Ordinal);
        Assert.Contains("// the app's own generator", migration.Up, StringComparison.Ordinal);
        Assert.Contains(Line, migration.Up, StringComparison.Ordinal);
        migration.Compiles();
    }

    [Fact]
    public void An_annotation_generator_that_drops_Levees_annotation_leaves_the_call_qualified_and_compiling()
    {
        var migration = Scaffold(People("plain"), People("named", Named), context => Services(context, [new LeveeDesignTimeServices()], new FilteringServices()));

        Assert.DoesNotContain("using Levee.EntityFrameworkCore;", migration.Code, StringComparison.Ordinal);
        Assert.Contains("global::Levee.EntityFrameworkCore.LeveeMigrationBuilderExtensions.EnableDeclaredSearch(migrationBuilder, TargetModel);", migration.Up, StringComparison.Ordinal);
        migration.Compiles();
    }

    /// <summary>
    /// EF's own composition, from the <c>[DesignTimeServicesReference]</c> Levee's targets write into each assembly compiled
    /// against it (this one, the Sample's adapters): found on the migrations project's assembly alone, or the startup
    /// project's alone (where EF also looks for the app's own design-time services, so not this one, which declares some),
    /// and on neither where neither names it.
    /// </summary>
    [Fact]
    public void EF_finds_Levees_services_on_the_migrations_or_the_startup_assembly()
    {
        var migrations = typeof(SearchMigrationScaffoldTests).Assembly;
        var startup = Assembly.Load("Sample.Adapters");
        var plain = typeof(object).Assembly;
        foreach (var named in new[] { migrations, startup })
        {
            Assert.Contains(named.GetCustomAttributes<DesignTimeServicesReferenceAttribute>(), a => a.TypeName.StartsWith("Levee.EntityFrameworkCore.LeveeDesignTimeServices,", StringComparison.Ordinal));
        }

        foreach (var (assembly, starting, found) in new[] { (migrations, plain, true), (plain, startup, true), (plain, plain, false) })
        {
            var migration = Scaffold(People("plain"), People("named", Named), c => Builder(assembly, starting).Build(c));
            Assert.True(found == migration.Up.Contains(Line, StringComparison.Ordinal), migration.Code);
        }
    }

    private static DesignTimeServicesBuilder Builder(Assembly assembly, Assembly startup) => new(assembly, startup, new OperationReporter(null), []);

    private static IDesignTimeServices Referenced(string type) => (IDesignTimeServices)Activator.CreateInstance(Type.GetType(type, throwOnError: true)!)!;

    /// <summary>The design-time services as EF's builder composes them for a context, in its order.</summary>
    private static ServiceProvider Services(DbContext context, IReadOnlyList<IDesignTimeServices> referenced, IDesignTimeServices? own = null)
    {
        var services = new ServiceCollection();
        services.AddDbContextDesignTimeServices(context);
        foreach (var reference in referenced)
        {
            reference.ConfigureDesignTimeServices(services);
        }
        var provider = typeof(NpgsqlDbContextOptionsBuilderExtensions).Assembly.GetCustomAttribute<DesignTimeProviderServicesAttribute>()!;
        Referenced($"{provider.TypeName}, {typeof(NpgsqlDbContextOptionsBuilderExtensions).Assembly.GetName().Name}").ConfigureDesignTimeServices(services);
        services.AddEntityFrameworkDesignTimeServices();
        own?.ConfigureDesignTimeServices(services);
        return services.BuildServiceProvider();
    }

    private static Scaffolded Scaffold(ScaffoldShape before, ScaffoldShape after, Func<DbContext, IServiceProvider>? compose = null)
    {
        using var next = ScaffoldedDb.Of(after);
        var services = (compose ?? (c => Services(c, [new LeveeDesignTimeServices()])))(next);
        using var scope = services.CreateScope();
        var dependencies = scope.ServiceProvider.GetRequiredService<MigrationsScaffolderDependencies>();
        var generator = dependencies.MigrationsCodeGeneratorSelector.Select(null);
        using var previous = ScaffoldedDb.Of(before);
        // The snapshot as dotnet ef wrote it before, compiled and read back through EF's processor, as the scaffolder reads it.
        var written = generator.GenerateSnapshot("Scaffolded", typeof(ScaffoldedDb), "Snapshot", previous.GetService<IDesignTimeModel>().Model);
        var snapshot = (ModelSnapshot)Activator.CreateInstance(Compiled(written).GetType("Scaffolded.Snapshot")!)!;
        var source = dependencies.SnapshotModelProcessor.Process(snapshot.Model)!.GetRelationalModel();
        var target = dependencies.Model.GetRelationalModel();
        var up = dependencies.MigrationsModelDiffer.GetDifferences(source, target);
        var down = up.Count > 0 ? dependencies.MigrationsModelDiffer.GetDifferences(target, source) : [];
        return new(up, generator.GenerateMigration("Scaffolded", "Next", up, down),
            generator.GenerateMetadata("Scaffolded", typeof(ScaffoldedDb), "Next", "20990101000000_Next", dependencies.Model));
    }

    private sealed record Scaffolded(IReadOnlyList<MigrationOperation> UpOperations, string Code, string Metadata)
    {
        public string Up => Body("void Up(");

        public string Down => Body("void Down(");

        private string Body(string method)
        {
            var start = Code.IndexOf('{', Code.IndexOf(method, StringComparison.Ordinal)) + 1;
            var end = Code.IndexOf("\n        }", start, StringComparison.Ordinal);
            return Code[start..end];
        }

        /// <summary>The migration and its Designer compiled as written, its Up run against its own TargetModel.</summary>
        public Migration Compiles()
        {
            var migration = (Migration)Activator.CreateInstance(Compiled(Code, Metadata).GetType("Scaffolded.Next")!)!;
            migration.ActiveProvider = "Npgsql.EntityFrameworkCore.PostgreSQL";
            Assert.NotEmpty(migration.UpOperations);
            return migration;
        }
    }

    private static Assembly Compiled(params string[] sources)
    {
        var references = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator).Select(p => MetadataReference.CreateFromFile(p));
        var compilation = CSharpCompilation.Create($"Scaffolded{Guid.NewGuid():N}",
            sources.Select(s => CSharpSyntaxTree.ParseText(s, CSharpParseOptions.Default.WithLanguageVersion(LanguageVersion.Latest))),
            references, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        using var image = new MemoryStream();
        var emitted = compilation.Emit(image);
        Assert.True(emitted.Success, string.Join("\n", emitted.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error)) + "\n" + string.Join("\n---\n", sources));
        image.Position = 0;
        return AssemblyLoadContext.Default.LoadFromStream(image);
    }

    /// <summary>An app's own design-time services: its C# operation writer, which marks what it writes.</summary>
    private sealed class AppsOwnServices : IDesignTimeServices
    {
        public void ConfigureDesignTimeServices(IServiceCollection serviceCollection) =>
            serviceCollection.AddSingleton<ICSharpMigrationOperationGenerator, MarkingGenerator>();

        private sealed class MarkingGenerator(CSharpMigrationOperationGeneratorDependencies dependencies) : CSharpMigrationOperationGenerator(dependencies)
        {
            public override void Generate(string builderName, IReadOnlyList<MigrationOperation> operations, IndentedStringBuilder builder)
            {
                builder.AppendLine("// the app's own generator");
                base.Generate(builderName, operations, builder);
            }
        }
    }

    /// <summary>An app's annotation generator that drops every annotation of Levee's from what EF writes.</summary>
    private sealed class FilteringServices : IDesignTimeServices
    {
        public void ConfigureDesignTimeServices(IServiceCollection serviceCollection) =>
            serviceCollection.AddSingleton<IAnnotationCodeGenerator, Filtering>();

        private sealed class Filtering(AnnotationCodeGeneratorDependencies dependencies) : NpgsqlAnnotationCodeGenerator(dependencies)
        {
            public override IEnumerable<IAnnotation> FilterIgnoredAnnotations(IEnumerable<IAnnotation> annotations) =>
                base.FilterIgnoredAnnotations(annotations).Where(a => !a.Name.StartsWith("Levee:", StringComparison.Ordinal));
        }
    }
}
