using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Levee.Docs.Tests;

/// <summary>
/// Levee's modules and their Host sides reach the rest of Levee's internals through <c>InternalsVisibleTo</c>, which grants a
/// whole assembly: what each one binds is listed beside it, so a change to that reach is a diff a reviewer sees.
/// </summary>
public sealed class ReachTests
{
    public static TheoryData<string> Reaching => [.. Inventory.Packages.Where(Lists).Select(p => p.Project)];

    [Theory]
    [MemberData(nameof(Reaching))]
    public void A_modules_reach_is_what_its_source_binds(string project) =>
        Repo.Holds($"src/{project}/{Reach.File}", Reach.Render(project, Reach.Of(Reach.Compile(project))));

    [Fact]
    public void Only_a_module_or_a_Host_side_lists_its_reach()
    {
        var listing = Inventory.Packages.Where(Lists).Select(p => p.Project).ToHashSet(StringComparer.Ordinal);
        var stale = Directory.GetDirectories(Repo.Path("src"))
            .Where(d => File.Exists(Path.Combine(d, Reach.File)) && !listing.Contains(Path.GetFileName(d)))
            .ToList();
        if (Repo.Writing)
        {
            stale.ForEach(d => File.Delete(Path.Combine(d, Reach.File)));
            return;
        }
        Assert.True(stale.Count == 0, $"{string.Join(", ", stale.Select(Path.GetFileName))} list a reach but aren't a module or a Host side: {Repo.Rewrite}.");
    }

    [Fact]
    public void A_friends_constant_is_reached_though_the_compiler_inlines_it()
    {
        var reached = Reach.Of(Module("""
            namespace Mod;

            [System.ComponentModel.Description(Core.Text.Matcher)]
            internal static class Uses
            {
                public static int Case(string s) => s switch { Core.Text.Pattern => 1, _ => 0 };
            }
            """));

        Assert.Equal(["Core.Text", "Core.Text.Matcher", "Core.Text.Pattern"], reached["Core"]);
    }

    [Fact]
    public void A_friends_member_implemented_overridden_or_made_is_reached()
    {
        var reached = Reach.Of(Module("""
            namespace Mod;

            internal sealed class Uses : Core.Base, Core.IStore
            {
                public void Keep() { }
                internal override void Step() { }
                public override void Run() { Core.Made made = new(); }
            }
            """));

        Assert.Equal(["Core.Base.Base()", "Core.Base.Step()", "Core.IStore", "Core.IStore.Keep()", "Core.Made", "Core.Made.Made()"], reached["Core"]);
    }

    [Fact]
    public void What_any_assembly_could_reach_and_the_modules_own_internals_arent_listed()
    {
        var reached = Reach.Of(Module("""
            namespace Mod;

            internal static class Uses
            {
                private const string Open = Core.Shown.Open;
                public static int Own() => Mine.Value + Core.Shown.Count();
            }

            internal static class Mine
            {
                internal const int Value = 1;
            }
            """));

        Assert.Empty(reached);
    }

    [Fact]
    public void Levees_own_modules_reach_what_no_name_in_their_source_spells()
    {
        // A constant of the sibling module, inlined by the compiler; the constructor of a module that declares none; an await using's disposal.
        Assert.Contains("Levee.Identity.StaffText.Matcher", Reach.Of(Reach.Compile("Levee.Identity.Host"))["Levee.Identity"]);
        Assert.Contains("Levee.LeveeModule.LeveeModule()", Reach.Of(Reach.Compile("Levee.Events"))["Levee"]);
        Assert.Contains("Levee.OwnedScope.DisposeAsync()", Reach.Of(Reach.Compile("Levee.Inbound"))["Levee"]);
    }

    [Fact]
    public void A_constructor_the_compiler_writes_reaches_the_base_constructor_it_calls()
    {
        var reached = Reach.Of(Module("namespace Mod; internal sealed class Implicit : Core.Base { internal override void Step() { } }"));

        Assert.Contains("Core.Base.Base()", reached["Core"]);
    }

    [Fact]
    public void A_primary_constructor_passing_its_base_nothing_reaches_the_base_constructor_it_calls()
    {
        var reached = Reach.Of(Module("namespace Mod; internal sealed class Primary(int n) : Core.Base { internal override void Step() => _ = n; }"));

        Assert.Contains("Core.Base.Base()", reached["Core"]);
    }

    [Theory]
    [InlineData("OptionalFirst")]
    [InlineData("ParameterlessFirst")]
    public void The_base_constructor_reached_is_the_one_base_picks_whatever_the_order_theyre_declared_in(string type)
    {
        var reached = Reach.Of(Module($"namespace Mod; internal sealed class Implicit : Core.{type};"));

        Assert.Equal([$"Core.{type}.{type}()"], reached["Core"]);
    }

    [Fact]
    public void A_disposal_a_using_runs_is_reached()
    {
        var reached = Reach.Of(Module("namespace Mod; internal static class Uses { static async System.Threading.Tasks.Task Use() { await using var lease = Core.Shown.Lease(); } }"));

        Assert.Equal(["Core.Lease", "Core.Lease.DisposeAsync()", "Core.Shown.Lease()"], reached["Core"]);
    }

    [Fact]
    public void The_disposal_reached_is_the_one_an_await_using_picks_among_overloads_and_bases()
    {
        static SortedSet<string> Using(string type) =>
            Reach.Of(Module($"namespace Mod; internal static class Uses {{ static async System.Threading.Tasks.Task Use(Core.{type} lease) {{ await using (lease) {{ }} }} }}"))["Core"];

        Assert.Equal(["Core.OptionalFirstLease.DisposeAsync()"], Using("OptionalFirstLease"));
        Assert.Equal(["Core.LeaseBase.DisposeAsync()"], Using("InheritedLease"));
    }

    [Fact]
    public void A_disposal_the_user_cant_reach_isnt_the_one_reached()
    {
        var reached = Reach.Of(Module("namespace Mod; internal static class Uses { static async System.Threading.Tasks.Task Use(Core.PrivateLease lease) { await using (lease) { } } }"));

        Assert.Empty(reached);
    }

    [Fact]
    public void A_list_pattern_and_an_awaits_completion_reach_the_members_they_run()
    {
        var listed = Reach.Of(Module("namespace Mod; internal static class Uses { static bool Two(Core.Listed l) => l is [_, _]; }"));
        var awaited = Reach.Of(Module("namespace Mod; internal static class Uses { static async System.Threading.Tasks.Task Wait(Core.Awaitable a) => await a; }"));

        Assert.Equal(["Core.Listed.Count", "Core.Listed.this[int].get"], listed["Core"]);
        Assert.Equal(["Core.Awaiter.IsCompleted.get"], awaited["Core"]);
    }

    [Fact]
    public void A_records_copy_constructor_reaches_no_parameterless_base_constructor()
    {
        var reached = Reach.Of(Module("namespace Mod; internal record Child(int X) : Core.Record(X);"));

        Assert.DoesNotContain("Core.Record.Record()", reached["Core"]);
        Assert.Contains("Core.Record.Record(int)", reached["Core"]);
    }

    [Fact]
    public void A_deconstruction_reaches_the_setter_it_writes_and_the_deconstruct_it_calls()
    {
        var written = Reach.Of(Module("namespace Mod; internal static class Uses { static void Write(Core.Context c) { int other; (c.Count, other) = (1, 2); } }"));
        var split = Reach.Of(Module("namespace Mod; internal static class Uses { static int Split(Core.Context c) { var (a, b) = c; return a + b; } }"));

        Assert.Equal(["Core.Context.Count.set"], written["Core"]);
        Assert.Equal(["Core.Context.Deconstruct(out int, out int)"], split["Core"]);
    }

    [Fact]
    public void A_public_property_with_an_internal_setter_is_reached_where_its_set_not_where_its_read()
    {
        var read = Reach.Of(Module("namespace Mod; internal static class Uses { static string? Read(Core.Context c) => c.Role; }"));
        var set = Reach.Of(Module("namespace Mod; internal static class Uses { static Core.Context Make() => new() { Role = \"r\" }; }"));

        Assert.Empty(read);
        Assert.Equal(["Core.Context.Role.init"], set["Core"]);
    }

    [Fact]
    public void A_protected_internal_member_is_reached_by_a_type_that_doesnt_derive_its_declarer()
    {
        var derived = Reach.Of(Module("namespace Mod; internal sealed class Derived : Core.Shared { int Read() => Peek() + this.Peek() + base.Peek(); }"));
        var throughBase = Reach.Of(Module("namespace Mod; internal sealed class Derived : Core.Shared { static int Read(Core.Shared other) => other.Peek(); }"));
        var unrelated = Reach.Of(Module("namespace Mod; internal static class Unrelated { static int Read(Core.Shared s) => s.Peek(); }"));

        Assert.Empty(derived);
        Assert.Equal(["Core.Shared.Peek()"], throughBase["Core"]);
        Assert.Equal(["Core.Shared.Peek()"], unrelated["Core"]);
    }

    [Fact]
    public void A_recorded_compile_the_compiler_wouldnt_take_isnt_read()
    {
        var refused = Assert.Throws<InvalidOperationException>(() => Reach.Compile(Path.GetTempPath(), ["/out:Mod.dll", "/langversion:nope"], []));

        Assert.Contains("isn't one the compiler takes", refused.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// A library built again with nothing changed keeps the record its last compile wrote and every file that record names,
    /// and one built after a named file went missing compiles again: what it reaches reads the same after any build.
    /// </summary>
    [Fact]
    public async Task A_compile_skipped_as_up_to_date_keeps_its_record_whole()
    {
        var dir = Directory.CreateTempSubdirectory("levee-reach-").FullName;
        try
        {
            // Beside it, as src/'s own are: imported where the SDK imports a Directory.Build.targets.
            await File.WriteAllTextAsync(Path.Combine(dir, "Directory.Build.targets"),
                $"""<Project><Import Project="{Repo.Path("src", "Directory.Build.targets")}" /></Project>""", Ct);
            await File.WriteAllTextAsync(Path.Combine(dir, "Mod.csproj"), $"""
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup><TargetFramework>net{Environment.Version.Major}.0</TargetFramework><IsPackable>true</IsPackable></PropertyGroup>
                </Project>
                """, Ct);
            await File.WriteAllTextAsync(Path.Combine(dir, "Words.cs"), """
                namespace Mod;
                internal static partial class Words
                {
                    [System.Text.RegularExpressions.GeneratedRegex("[a-z]+")]
                    internal static partial System.Text.RegularExpressions.Regex Word();
                }
                """, Ct);
            var record = Path.Combine(dir, "obj", "compile.Debug");
            var generating = Path.Combine(dir, "obj", "Debug", $"net{Environment.Version.Major}.0", "generating");

            await BuildAsync(dir);
            var generated = await File.ReadAllLinesAsync(record + ".generated", Ct);
            await BuildAsync(dir);

            // Skipped: the compiler's own folder, emptied before each compile, is empty.
            Assert.Empty(Directory.EnumerateFileSystemEntries(generating));
            Assert.NotEmpty(generated);
            Assert.Equal(generated, await File.ReadAllLinesAsync(record + ".generated", Ct));
            Assert.All(generated, g => Assert.True(File.Exists(Path.GetFullPath(g, dir)), $"{g} is gone"));
            Assert.Equal("Mod", Reach.Compile(dir, await File.ReadAllLinesAsync(record + ".args", Ct), generated).AssemblyName);

            File.Delete(Path.GetFullPath(generated[0], dir));
            await BuildAsync(dir);

            Assert.True(File.Exists(Path.GetFullPath(generated[0], dir)), $"{generated[0]} isn't made again");
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void A_compile_with_an_error_isnt_read()
    {
        var refused = Assert.Throws<InvalidOperationException>(() => Reach.Whole(Module("namespace Mod; internal static class Uses { static int X => Core.Text.Gone; }")));

        Assert.Contains("doesn't compile as its build did", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_warning_the_build_raises_as_an_error_doesnt_refuse_the_compile()
    {
        var compilation = Module("namespace Mod; internal static class Uses { static void X() { int unused; } }", warningsAsErrors: true);

        Assert.Same(compilation, Reach.Whole(compilation));
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>A Debug build from the repo's root, so its global.json picks the SDK, as the CLI runs one: bounded, no server left behind.</summary>
    private static async Task BuildAsync(string dir)
    {
        var ran = await Levee.Cli.Child.RunAsync(
            Levee.Cli.Child.Dotnet(["build", Path.Combine(dir, "Mod.csproj"), "-nologo", "-c", "Debug", .. Levee.Cli.Child.NoBuildServers], Repo.Root),
            Levee.Cli.Child.Build, Ct);
        Assert.True(ran.Code == 0, ran.Said);
    }

    private static bool Lists(Inventory.Package package) => package.Group is Inventory.Group.Module or Inventory.Group.HostSide;

    private static readonly MetadataReference[] Framework =
        [.. ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator).Select(p => MetadataReference.CreateFromFile(p))];

    /// <summary>"Mod", compiled against "Core", which lets it see its internals.</summary>
    private static CSharpCompilation Module(string source, bool warningsAsErrors = false)
    {
        var core = CSharpCompilation.Create("Core", [CSharpSyntaxTree.ParseText("""
            [assembly: System.Runtime.CompilerServices.InternalsVisibleTo("Mod")]
            namespace Core;

            internal static class Text
            {
                internal const string Matcher = "m";
                internal const string Pattern = "p";
            }

            public static class Shown
            {
                public const string Open = "o";
                public static int Count() => 0;
                internal static Lease Lease() => new();
            }

            internal interface IStore
            {
                void Keep();
            }

            public abstract class Base
            {
                internal Base() { }
                internal abstract void Step();
                public virtual void Run() { }
            }

            internal sealed class Lease : System.IAsyncDisposable
            {
                public System.Threading.Tasks.ValueTask DisposeAsync() => default;
            }

            public class OptionalFirstLease
            {
                internal System.Threading.Tasks.ValueTask DisposeAsync(int value = 0) => default;
                internal System.Threading.Tasks.ValueTask DisposeAsync() => default;
            }

            public class LeaseBase
            {
                internal System.Threading.Tasks.ValueTask DisposeAsync() => default;
            }

            public sealed class InheritedLease : LeaseBase;

            public sealed class PrivateLease : System.IAsyncDisposable
            {
                System.Threading.Tasks.ValueTask System.IAsyncDisposable.DisposeAsync() => default;
            }

            public sealed class Listed
            {
                internal int Count => 2;
                public int this[int i] { internal get => i; set { } }
            }

            public sealed class Awaitable
            {
                public Awaiter GetAwaiter() => new();
            }

            public sealed class Awaiter : System.Runtime.CompilerServices.INotifyCompletion
            {
                public bool IsCompleted { internal get => true; set { } }
                public void GetResult() { }
                public void OnCompleted(System.Action continuation) { }
            }

            public abstract record Record
            {
                internal Record() { }
                internal Record(int x) { }
            }

            public abstract class OptionalFirst
            {
                internal OptionalFirst(int value = 0) { }
                internal OptionalFirst() { }
            }

            public abstract class ParameterlessFirst
            {
                internal ParameterlessFirst() { }
                internal ParameterlessFirst(int value = 0) { }
            }

            internal sealed class Made
            {
                internal Made() { }
            }

            public sealed class Context
            {
                public string? Role { get; internal init; }
                public int Count { get; internal set; }
                internal void Deconstruct(out int a, out int b) => (a, b) = (0, 1);
            }

            public class Shared
            {
                protected internal int Peek() => 0;
            }
            """)], Framework, new(OutputKind.DynamicallyLinkedLibrary));
        using var image = new MemoryStream();
        Assert.True(core.Emit(image).Success);
        return Reach.Whole(CSharpCompilation.Create("Mod", [CSharpSyntaxTree.ParseText(source)], [.. Framework, MetadataReference.CreateFromImage(image.ToArray())],
            new(OutputKind.DynamicallyLinkedLibrary, generalDiagnosticOption: warningsAsErrors ? ReportDiagnostic.Error : ReportDiagnostic.Default)));
    }
}
