using System.Globalization;
using Microsoft.CodeAnalysis;

namespace Levee.Analyzers.Tests;

/// <summary>
/// A credential an entity keeps sealed is a record of text, its secrets marked, printed by the build with its secrets left
/// out, wherever it's declared and wherever it's sealed (LEVEE125).
/// </summary>
public sealed class CredentialTests
{
    private static Task<Probe.Output> Compile(string role, string code, string assembly = "App", params MetadataReference[] more) =>
        Probe.CompileAsync(role, "using System;\nusing Levee;\n" + code, assembly + "." + role, [GeneratorTests.Levee, GeneratorTests.Di, GeneratorTests.Configuration, .. more]);

    private static string Message(Diagnostic d) => d.GetMessage(CultureInfo.InvariantCulture);

    private const string Holder = "\npublic sealed class Holder\n{\n    public Sealed<AcmeKey>? Key { get; private set; }\n\n    public void Set(AcmeKey key) => Key = Sealed.Of(key);\n}";

    [Fact]
    public async Task A_credential_record_of_text_is_printed_without_its_secrets_and_published()
    {
        var output = await Compile("Domain",
            "namespace App.Domain;\n[Credential] public sealed partial record AcmeKey(string Account, [property: Secret] string Key, string? Region = null);" + Holder);

        Assert.Empty(output.Errors);
        var printing = output.Generated("Levee.Credentials.g.cs");
        Assert.Contains("builder.Append(\"Account = \").Append((object?)this.Account);", printing, StringComparison.Ordinal);
        Assert.Contains("builder.Append(\", Key = [secret]\");", printing, StringComparison.Ordinal);
        Assert.Contains("[assembly: global::Levee.LeveeCredential(typeof(global::App.Domain.AcmeKey))]", output.Generated("Levee.Assembly.g.cs"), StringComparison.Ordinal);
    }

    public static TheoryData<string, string> Malformed() => new()
    {
        { "[Credential] public sealed record AcmeKey(string Account, [property: Secret] string Key);", "it isn't partial" },
        { "[Credential] public partial record AcmeKey(string Account, [property: Secret] string Key);", "it isn't a sealed record class of its own" },
        { "[Credential] public sealed partial class AcmeKey { [Secret] public string Key { get; init; } = \"\"; }", "it isn't a sealed record class of its own" },
        { "[Credential] public sealed partial record AcmeKey(string Account, [property: Secret] string Key, int Port);", "its Port is a int, and a credential is sealed and sent as text" },
        { "[Credential] public sealed partial record AcmeKey(string Account, [property: Secret] string Key) { public string Bearer => \"Bearer \" + Key; }", "its Bearer isn't one of its parameters" },
        { "[Credential] public sealed partial record AcmeKey(string Account, string Key);", "none of its members is marked [Secret]" },
        { "[Credential] public sealed partial record AcmeKey(string Account, [property: Secret] string Key) { public override string ToString() => Key; }", "its own ToString prints it" },
        { "[Credential] public sealed partial record AcmeKey;", "it has no parameters" },
        { "[Credential, Settings(\"Acme\")] public sealed partial record AcmeKey(string Account, [property: Secret] string Key);", "it's also a [Settings] record" },
    };

    [Theory]
    [MemberData(nameof(Malformed))]
    public async Task A_credential_a_seal_cant_read_or_that_would_print_its_secrets_is_refused_where_its_declared(string declaration, string refused)
    {
        var output = await Compile("Domain", "namespace App.Domain;\n" + declaration);

        var error = Assert.Single(output.Errors, d => d.Id == "LEVEE125");
        Assert.Contains(refused, Message(error), StringComparison.Ordinal);
        Assert.Contains("Fix: ", Message(error), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("public sealed class Holder { public Sealed<AcmeKey>? Key { get; private set; } }")]
    [InlineData("public static class Holder { public static object Seal(AcmeKey key) => Sealed.Of(key); }")]
    public async Task A_record_sealed_without_being_marked_a_credential_is_refused_where_its_sealed(string use)
    {
        var output = await Compile("Domain", "namespace App.Domain;\npublic sealed record AcmeKey(string Account, string Key);\n" + use);

        var error = Assert.Single(output.Errors, d => d.Id == "LEVEE125");
        Assert.Contains("App.Domain.AcmeKey is sealed as a credential (Sealed<App.Domain.AcmeKey>), but it isn't marked [Credential]", Message(error), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_helper_generic_over_what_it_seals_is_judged_where_its_given_a_type()
    {
        var output = await Compile("Domain", "namespace App.Domain;\npublic static class Seals\n{\n    public static Sealed<T> Of<T>(T credential) where T : class => Sealed.Of(credential);\n}");

        Assert.Empty(output.Errors);
    }

    [Theory]
    [InlineData("var key = Seals.Of(new AcmeKey(\"a\", \"k\"));")]
    [InlineData("var keys = Seals.Many<AcmeKey>([]);")]
    public async Task A_helper_given_a_record_that_isnt_a_credential_is_refused_where_its_called(string call)
    {
        var output = await Compile("Domain", "namespace App.Domain;\npublic sealed record AcmeKey(string Account, string Key);\npublic static class Seals\n{\n"
            + "    public static Sealed<T> Of<T>(T credential) where T : class => Sealed.Of(credential);\n"
            + "    public static System.Collections.Generic.List<Sealed<T>> Many<T>(T[] credentials) where T : class => [];\n}\n"
            + "public static class Use\n{\n    public static void Run()\n    {\n        " + call + "\n    }\n}");

        var error = Assert.Single(output.Errors, d => d.Id == "LEVEE125");
        Assert.Contains("App.Domain.AcmeKey", Message(error), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_credential_declared_in_Kernel_is_sealed_clean_in_Domain()
    {
        var kernel = await Compile("Kernel", "namespace App.Kernel;\n[Credential] public sealed partial record AcmeKey(string Account, [property: Secret] string Key);");
        Assert.Empty(kernel.Errors);

        var domain = await Compile("Domain", "using App.Kernel;\nnamespace App.Domain;" + Holder, more: kernel.Reference());

        Assert.Empty(domain.Errors);
    }

    [Fact]
    public async Task A_credential_from_an_assembly_Levee_didnt_print_is_refused_where_its_sealed()
    {
        // No role: Levee's generator doesn't run there, so nothing wrote how the record prints.
        var unprinted = await Compile("", "namespace App.Kernel;\n[Credential] public sealed partial record AcmeKey(string Account, [property: Secret] string Key);");

        var domain = await Compile("Domain", "using App.Kernel;\nnamespace App.Domain;\npublic sealed class Holder { public Sealed<AcmeKey>? Key { get; private set; } }",
            more: unprinted.Reference());

        var error = Assert.Single(domain.Errors, d => d.Id == "LEVEE125");
        Assert.Contains("App. was built without Levee's generator writing how it prints", Message(error), StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_generators_word_on_a_credential_written_by_hand_is_refused()
    {
        var output = await Compile("Domain", "[assembly: LeveeCredential(typeof(App.Domain.AcmeKey))]\nnamespace App.Domain;\npublic sealed record AcmeKey(string Key);");

        Assert.Contains("LEVEE020", output.Ids);
    }
}
