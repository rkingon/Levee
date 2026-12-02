using System.ComponentModel;
using System.Reflection;
using System.Reflection.Emit;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Levee;
using Levee.Tests;

[assembly: Vocabulary(typeof(VocabularyTerms))]

namespace Levee.Tests;

// Wire names no other test's record takes, so this assembly's vocabulary describes only these.
public static class VocabularyTerms
{
    public const string Surname = "Surname as on record.";

    [JsonPropertyName("date_of_birth")]
    public const string BirthDate = "Date of birth, YYYY-MM-DD.";

    public const string Postcode = "A five-digit zip.";
}

public sealed record Registrant(string Surname, [property: JsonPropertyName("date_of_birth")] DateOnly Born, Zip? Postcode = null);

[Operation("probe.registrant", "member", Platform = true)]
public sealed record FindRegistrant([property: Description(VocabularyTerms.Surname)] string Surname, string Nickname) : IOperation<IReadOnlyList<Registrant>>;

internal sealed class FindRegistrantHandler : IOperationHandler<FindRegistrant, IReadOnlyList<Registrant>>
{
    public Task<Result<IReadOnlyList<Registrant>>> HandleAsync(FindRegistrant operation, OperationContext context, CancellationToken ct) =>
        Task.FromResult<Result<IReadOnlyList<Registrant>>>(Array.Empty<Registrant>());
}

/// <summary>
/// The schemas take a member's term from its assembly's vocabulary as the generator does for <c>catalog.json</c>, so
/// MCP's tools, <c>/ops</c> and the published catalog say the same of each member.
/// </summary>
public sealed class VocabularySchemaTests
{
    [Fact]
    public void A_member_with_no_description_of_its_own_is_described_by_its_wire_names_term()
    {
        var registrant = LeveeJson.Schema(typeof(Registrant))["properties"]!;
        var find = LeveeJson.Schema(typeof(FindRegistrant))["properties"]!;

        Assert.Equal("Surname as on record.", registrant["surname"]!["description"]!.GetValue<string>());
        Assert.Equal("Date of birth, YYYY-MM-DD.", registrant["date_of_birth"]!["description"]!.GetValue<string>());
        // A value object with a default is filled in from its record: its term is too.
        Assert.Equal("A five-digit zip.", registrant["postcode"]!["description"]!.GetValue<string>());
        Assert.Equal("Surname as on record.", find["surname"]!["description"]!.GetValue<string>());
        Assert.Null(find["nickname"]!["description"]);
    }

    /// <summary>A vocabulary is its own assembly's: another's member under the same wire name isn't described by it.</summary>
    [Fact]
    public void A_type_of_an_assembly_with_no_vocabulary_is_described_by_its_own_alone()
    {
        var unlisted = AssemblyBuilder.DefineDynamicAssembly(new AssemblyName("Unlisted"), AssemblyBuilderAccess.Run).DefineDynamicModule("Unlisted")
            .DefineType("Unlisted.Person", TypeAttributes.Public | TypeAttributes.Sealed);
        var surname = unlisted.DefineField("_surname", typeof(string), FieldAttributes.Private);
        var getter = unlisted.DefineMethod("get_Surname", MethodAttributes.Public | MethodAttributes.SpecialName | MethodAttributes.HideBySig, typeof(string), Type.EmptyTypes);
        var il = getter.GetILGenerator();
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldfld, surname);
        il.Emit(OpCodes.Ret);
        unlisted.DefineProperty("Surname", PropertyAttributes.None, typeof(string), null).SetGetMethod(getter);

        var properties = LeveeJson.Schema(unlisted.CreateType())["properties"]!;

        Assert.NotNull(properties["surname"]);
        Assert.Null(properties["surname"]!["description"]);
    }

    [Fact]
    public void The_schema_and_the_contract_the_generator_wrote_describe_each_member_alike()
    {
        var written = typeof(VocabularySchemaTests).Assembly.GetCustomAttributes<LeveeContractAttribute>().Single(c => c.Operation == typeof(FindRegistrant));
        using var contract = JsonDocument.Parse(written.Contract);
        foreach (var type in contract.RootElement.GetProperty("types").EnumerateObject().Where(t => t.Value.GetProperty("kind").GetString() == "record"))
        {
            var schema = LeveeJson.Schema(typeof(VocabularySchemaTests).Assembly.GetType(type.Name, throwOnError: true)!)["properties"]!.AsObject();
            foreach (var member in type.Value.GetProperty("members").EnumerateArray())
            {
                var said = member.TryGetProperty("description", out var description) ? description.GetString() : null;
                Assert.Equal(said, schema[member.GetProperty("name").GetString()!]!["description"]?.GetValue<string>());
            }
        }
    }
}
