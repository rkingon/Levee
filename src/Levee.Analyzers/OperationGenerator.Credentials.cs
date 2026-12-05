using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Levee.Analyzers;

/// <summary>
/// Credential records (<c>[Credential]</c>), what an entity keeps sealed: each held to the shape a seal reads by member, text
/// alone (LEVEE125), printed without its secrets, and published on the assembly so a project that seals one from here knows
/// it prints so.
/// </summary>
public sealed partial class OperationGenerator
{
    internal const string CredentialAttribute = "Levee.CredentialAttribute";

    /// <summary>The conventional shape, <paramref name="name"/> the record's own.</summary>
    internal static string CredentialShape(string name) =>
        $"[Credential] public sealed partial record {name}(string <YourAccount>, [property: Secret] string <YourKey>): every member text the vendor issued, "
        + "each secret marked, printed by the build with its secrets left out";

    private sealed record CredentialModel(INamedTypeSymbol Type, IReadOnlyList<(string Name, bool Secret)> Members);

    /// <summary>The records this assembly marks [Credential] that a seal can read; any it can't, refused (LEVEE125).</summary>
    private static List<CredentialModel> CredentialsOf(List<INamedTypeSymbol> own, SourceProductionContext context)
    {
        var found = new List<CredentialModel>();
        foreach (var type in own.Where(t => t.GetAttributes().Any(a => a.AttributeClass?.ToDisplayString() == CredentialAttribute)))
        {
            void Report(string problem, string? fix = null) => context.ReportDiagnostic(Diagnostic.Create(Descriptors.MalformedCredential,
                type.Locations.FirstOrDefault() ?? Location.None, type.ToDisplayString(), problem, fix ?? CredentialShape(type.Name)));
            if (!type.IsRecord || type.TypeKind != TypeKind.Class || !type.IsSealed || type.IsGenericType || type.ContainingType is not null || type.IsFileLocal
                || type.BaseType?.SpecialType != SpecialType.System_Object)
            {
                Report("it isn't a sealed record class of its own (top-level, not generic, deriving nothing), which a seal reads member by member");
                continue;
            }
            if (type.GetAttributes().Any(a => a.AttributeClass?.ToDisplayString() == "Levee.SettingsAttribute"))
            {
                Report("it's also a [Settings] record, which the deployment sets for every tenant, where a credential is one connection's, sealed on its row",
                    $"one or the other: the platform's own key a [Settings] record's [property: Secret], a tenant's own a [Credential] record of its own, {type.Name}(string <YourAccount>, [property: Secret] string <YourKey>)");
                continue;
            }
            if (!type.DeclaringSyntaxReferences.Any(r => r.GetSyntax() is RecordDeclarationSyntax d && d.Modifiers.Any(SyntaxKind.PartialKeyword)))
            {
                Report("it isn't partial, and a record's ToString prints every member it has, its secrets too",
                    $"declare it partial, {type.DeclaredAccessibility.ToString().ToLowerInvariant()} sealed partial record {type.Name}: the build writes how it prints, its secrets left out");
                continue;
            }
            var primary = type.InstanceConstructors.FirstOrDefault(c => c.DeclaringSyntaxReferences.Any(r => r.GetSyntax() is RecordDeclarationSyntax));
            if (primary is null || primary.Parameters.Length == 0)
            {
                Report("it has no parameters, and what's sealed is its parameters");
                continue;
            }
            if (primary.Parameters.FirstOrDefault(p => p.Type.SpecialType != SpecialType.System_String) is { } typed)
            {
                Report($"its {typed.Name} is a {typed.Type.ToDisplayString()}, and a credential is sealed and sent as text",
                    $"take it as text, string {typed.Name} (string? where a credential may not have one), and parse it where the vendor's adapter reads it");
                continue;
            }
            // A property no parameter sets is computed from the others, or set by no one: a send reads the sealed members by name, never by running a getter.
            var names = new HashSet<string>(primary.Parameters.Select(p => p.Name), StringComparer.Ordinal);
            if (type.GetMembers().OfType<IPropertySymbol>().FirstOrDefault(p => !p.IsStatic && !p.IsImplicitlyDeclared && !names.Contains(p.Name)) is { } other)
            {
                Report($"its {other.Name} isn't one of its parameters, so it isn't sealed and a send can't read it",
                    $"make it a parameter, {type.Name}(<YourMembers>, string {other.Name}), or leave it to the adapter that reads the credential");
                continue;
            }
            var members = primary.Parameters.Select(p => (p.Name, Secret: type.GetMembers(p.Name).OfType<IPropertySymbol>().Any(m => MarkedSecret(type, m)))).ToList();
            if (!members.Any(m => m.Secret))
            {
                Report("none of its members is marked [Secret], and what's sealed is a secret",
                    $"mark the key, the token or the password: {type.Name}(string <YourAccount>, [property: Secret] string <YourKey>); a record with nothing secret is a setting or a value of the entity's own");
                continue;
            }
            if (type.GetMembers().OfType<IMethodSymbol>().FirstOrDefault(m => !m.IsImplicitlyDeclared && m.Name is "ToString" or "PrintMembers") is { } printing)
            {
                Report($"its own {printing.Name} prints it as it chooses, where the build writes how it prints with its secrets left out",
                    $"remove {printing.Name}; the record prints as the compiler's does, its secrets as [secret]");
                continue;
            }
            found.Add(new CredentialModel(type, members));
        }
        return found;
    }

    /// <summary>The assembly's word on its credentials: each printed by the build, so another assembly may seal it (LEVEE125).</summary>
    private static void PublishCredentials(StringBuilder source, List<CredentialModel> credentials)
    {
        foreach (var credential in credentials)
        {
            source.AppendLine($"[assembly: global::Levee.LeveeCredential(typeof({credential.Type.ToDisplayString(Global)}))]");
        }
    }

    private static void PrintCredentials(SourceProductionContext context, List<CredentialModel> credentials) =>
        Print(context, "Levee.Credentials.g.cs", [.. credentials.Select(c => (c.Type, c.Members))]);
}
