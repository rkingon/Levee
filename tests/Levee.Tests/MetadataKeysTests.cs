using System.Reflection;
using System.Reflection.Emit;
using System.Text.Json;
using Levee.AspNetCore;

namespace Levee.Tests;

/// <summary>GET /ops' metadata: a key for every attribute, whatever the names its types have.</summary>
public sealed class MetadataKeysTests
{
    private static string Written(params Attribute[] metadata) =>
        JsonSerializer.Serialize(LeveeEndpointRouteBuilderExtensions.Metadata(metadata, LeveeJson.Options), LeveeJson.Options);

    [Fact]
    public void Attributes_of_names_none_shares_are_written_as_before()
    {
        // What 0.19 wrote: each by its short name, in the order declared.
        Assert.Equal("""{"Turn":{"reach":"outside","pinned":true},"Label":{"text":"once"},"Kind":{"of":"suffixed"}}""",
            Written(new TurnAttribute(Reach.Outside) { Pinned = true }, new LabelAttribute("once"), new KindAttribute("suffixed")));
    }

    [Fact]
    public void A_name_another_language_allows_takes_no_key_a_repeat_has()
    {
        // Label#1Attribute: no C# name, but a CLR one (F#'s ``Label#1Attribute``).
        var module = AssemblyBuilder.DefineDynamicAssembly(new AssemblyName("Elsewhere"), AssemblyBuilderAccess.Run).DefineDynamicModule("Elsewhere");
        var type = module.DefineType("Label#1Attribute", TypeAttributes.Public | TypeAttributes.Sealed, typeof(Attribute));
        type.DefineDefaultConstructor(MethodAttributes.Public);
        var odd = (Attribute)Activator.CreateInstance(type.CreateType())!;

        var written = LeveeEndpointRouteBuilderExtensions.Metadata([new LabelAttribute("first"), new LabelAttribute("second"), odd], LeveeJson.Options);

        Assert.Equal(["Label#1", "Label#1~2", "Label#2"], written.Keys.Order(StringComparer.Ordinal));
        Assert.Equal(["first", "second"], [written["Label#1~2"]["text"]!.GetValue<string>(), written["Label#2"]["text"]!.GetValue<string>()]);
        Assert.Empty(written["Label#1"]);
    }
}
