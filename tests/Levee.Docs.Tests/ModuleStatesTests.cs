using System.Reflection;
using System.Text.RegularExpressions;
using Levee.EntityFrameworkCore;

namespace Levee.Docs.Tests;

/// <summary>
/// Levee's SQL states are one space across its core and its modules: each declared by one owner, and each one a module's SQL
/// raises its own or core's, so a moved state answers as it did and no two features answer one state two ways. Every
/// package is loaded here by name, so the inventory is every module Levee ships, not the ones a test happened to load.
/// </summary>
public sealed partial class ModuleStatesTests
{
    private static readonly List<Assembly> Shipped = [.. Inventory.Packages.Where(p => p.Library).Select(p => Assembly.Load(p.Project))];

    [Fact]
    public void Every_module_type_a_package_holds_is_the_one_it_declares()
    {
        foreach (var assembly in Shipped)
        {
            var declared = assembly.GetCustomAttributes<LeveeModuleAttribute>().Select(a => a.Module.FullName!).Order(StringComparer.Ordinal);
            var held = assembly.GetTypes().Where(t => !t.IsAbstract && t.IsSubclassOf(typeof(LeveeModule))).Select(t => t.FullName!).Order(StringComparer.Ordinal);

            Assert.Equal(held, declared);
        }
    }

    [Fact]
    public void Every_LV_state_is_declared_once_across_core_and_its_modules()
    {
        var core = typeof(LeveeSchema).GetFields(BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Static)
            .Where(f => f.IsLiteral && f.FieldType == typeof(string)).Select(f => (string)f.GetRawConstantValue()!).Where(IsLevees).ToList();
        var modules = Shipped.SelectMany(a => a.GetCustomAttributes<LeveeModuleAttribute>())
            .Select(a => (LeveeModule)Activator.CreateInstance(a.Module, nonPublic: true)!)
            .OfType<ISchemaModule>()
            .Select(m => (((LeveeModule)m).Name, m.Schema))
            .ToList();
        Assert.NotEmpty(modules);

        var owners = core.Select(s => (State: s, Owner: "core")).Concat(modules.SelectMany(m => m.Schema.States.Keys.Select(s => (State: s, Owner: m.Name)))).ToList();
        Assert.All(owners, o => Assert.True(IsLevees(o.State), $"{o.Owner} declares {o.State}, which isn't LVnnn."));
        Assert.Empty(owners.GroupBy(o => o.State).Where(g => g.Count() > 1).Select(g => $"{g.Key}: {string.Join(", ", g.Select(o => o.Owner))}"));
        foreach (var (name, schema) in modules)
        {
            Assert.All(Raised(schema.Install("public")), state =>
            {
                Assert.True(IsLevees(state), $"{name} raises {state}, which Postgres refuses: a SQLSTATE is upper case.");
                Assert.True(schema.States.ContainsKey(state) || core.Contains(state), $"{name} raises {state}, declared by no one");
            });
        }
        Assert.All(Raised(LeveeSchema.Create("public")), state => Assert.Contains(state, core));
    }

    [Fact]
    public void A_raised_state_is_read_however_the_sql_spells_errcode_and_as_written()
    {
        var raised = Raised("""
            raise exception 'a' using errcode = 'LV901';
            RAISE EXCEPTION 'b' USING ERRCODE='lv902';
            raise exception 'not ours' using errcode = '42501';
            raise exception 'c'
              using
                ErrCode
                  =  'LV903',
                hint = 'd';
            """);

        Assert.Equal(["LV901", "lv902", "LV903"], raised);
        Assert.False(IsLevees("lv902"));
    }

    /// <summary>Each state the SQL raises that's meant as Levee's, as written: Postgres's own (42501) aren't Levee's to declare.</summary>
    private static List<string> Raised(string sql) =>
        [.. Errcode().Matches(sql).Select(m => m.Groups[1].Value).Where(s => LevLike().IsMatch(s)).Distinct(StringComparer.Ordinal)];

    private static bool IsLevees(string state) => LevState().IsMatch(state);

    [GeneratedRegex(@"errcode\s*=\s*'([^']*)'", RegexOptions.IgnoreCase)]
    private static partial Regex Errcode();

    [GeneratedRegex("^LV[0-9]{3}$", RegexOptions.IgnoreCase)]
    private static partial Regex LevLike();

    [GeneratedRegex("^LV[0-9]{3}$")]
    private static partial Regex LevState();
}
