using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Levee.Analyzers;

/// <summary>
/// Settings records (<c>[Settings("Section")]</c>): each held to the one shape its registration can bind (LEVEE120), bound by
/// the project's generated registration, printed without its secrets, and published on the assembly so a root's committed
/// files are checked for them (LEVEE037).
/// </summary>
public sealed partial class OperationGenerator
{
    private const string SettingsAttribute = "Levee.SettingsAttribute";

    private static readonly Regex SectionPath = new("^[A-Za-z][A-Za-z0-9]*(?:_[A-Za-z0-9]+)*(?::[A-Za-z][A-Za-z0-9]*(?:_[A-Za-z0-9]+)*)*$", RegexOptions.CultureInvariant);

    private sealed record SettingsModel(INamedTypeSymbol Type, string Section, List<SettingModel> Members, INamedTypeSymbol? Adapter, INamedTypeSymbol? KeyOf);

    private sealed record SettingModel(IParameterSymbol Parameter, ITypeSymbol Converted, bool Required, bool Secret, string? Fallback);

    /// <summary>
    /// The records this assembly declares with [Settings], each one its registration can bind; any it can't, or that no
    /// composition would, refused (LEVEE120).
    /// </summary>
    private static List<SettingsModel> SettingsOf(List<INamedTypeSymbol> own, Role role, bool composed, bool application, List<AdapterModel> adapters,
        SourceProductionContext context)
    {
        var found = new List<SettingsModel>();
        foreach (var type in own)
        {
            if (type.GetAttributes().FirstOrDefault(a => a.AttributeClass?.ToDisplayString() == SettingsAttribute) is not { } attribute)
            {
                continue;
            }
            var section = attribute.ConstructorArguments.FirstOrDefault().Value as string ?? "";
            var adapter = attribute.NamedArguments.FirstOrDefault(a => a.Key == "Adapter").Value.Value as INamedTypeSymbol;
            var keyOf = attribute.NamedArguments.FirstOrDefault(a => a.Key == "KeyOf").Value.Value as INamedTypeSymbol;
            void Report(string problem) => context.ReportDiagnostic(Diagnostic.Create(Descriptors.MalformedSettings, type.Locations.FirstOrDefault() ?? Location.None,
                type.ToDisplayString(), problem));
            var shape = $"[Settings(\"{(SectionPath.IsMatch(section) ? section : "<YourSection>")}\")] internal sealed record {type.Name}(<YourSettings>)";

            if (!(role is Role.Application or Role.Adapter or Role.Infrastructure or Role.Composition or Role.Host or Role.Tool || Roles.IsTest(role)))
            {
                Report($"it's in a {role} project, which no composition binds settings from. Fix: declare it in Application if a handler takes it, in the Adapter "
                    + "project whose adapter does, or in Composition if what the app composes there does");
                continue;
            }
            if (composed && (role is Role.Host or Role.Tool || Roles.ComposesTests(role)))
            {
                Report($"this {role} is composed by the Composition project, whose registration doesn't reach a record of the {role}'s. Fix: declare it in the "
                    + "Composition project, or in the Application or Adapter project whose code takes it");
                continue;
            }
            if (!composed && !application && (role is Role.Host or Role.Tool || Roles.ComposesTests(role)))
            {
                Report($"this {role} composes no application, so no AddLeveeOperations is written to bind it. Fix: declare it in the app's Composition, Application or "
                    + $"Adapter project and compose with AddLeveeOperations(configuration); a {role} that composes nothing of the app's reads its own configuration");
                continue;
            }
            if (!type.IsRecord || type.TypeKind != TypeKind.Class || !type.IsSealed || type.IsGenericType || type.ContainingType is not null || type.IsFileLocal
                || type.DeclaredAccessibility is not (Accessibility.Internal or Accessibility.Public) || type.BaseType?.SpecialType != SpecialType.System_Object)
            {
                Report($"it isn't a sealed record class of its own (top-level, internal or public, not generic, deriving nothing), which its registration makes from its parameters. Fix: {shape}");
                continue;
            }
            if (!SectionPath.IsMatch(section))
            {
                Report($"its section, '{section}', isn't a configuration path its keys can be read under (letters and digits, a word per segment, joined by ':'). "
                    + $"Fix: name it as its keys begin, [Settings(\"<YourSection>\")] or [Settings(\"<YourSection>:<YourPart>\")]");
                continue;
            }
            var primary = type.InstanceConstructors.FirstOrDefault(c => c.DeclaringSyntaxReferences.Any(r => r.GetSyntax() is RecordDeclarationSyntax));
            if (primary is null || primary.Parameters.Length == 0)
            {
                Report($"it has no parameters, and its settings are its parameters. Fix: {shape}");
                continue;
            }
            var names = new HashSet<string>(primary.Parameters.Select(p => p.Name), StringComparer.Ordinal);
            if (type.GetMembers().OfType<IPropertySymbol>().FirstOrDefault(p => !p.IsStatic && !p.IsImplicitlyDeclared && p.SetMethod is not null && !names.Contains(p.Name))
                is { } unbound)
            {
                Report($"its {unbound.Name} isn't one of its parameters, so nothing binds it. Fix: make it a parameter, {type.Name}(<YourSettings>, {unbound.Type.ToDisplayString()} {unbound.Name})");
                continue;
            }
            static ITypeSymbol Converted(IParameterSymbol p) =>
                p.Type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullable
                    ? nullable.TypeArguments[0]
                    : p.Type.WithNullableAnnotation(NullableAnnotation.NotAnnotated);
            if (primary.Parameters.FirstOrDefault(p => !Settable(Converted(p))) is { } unsettable)
            {
                Report($"its {unsettable.Name} is a {unsettable.Type.ToDisplayString()}, which no one setting holds. Fix: take it as text, a number (int, long, double, decimal), "
                    + "a bool, a TimeSpan, a Guid, an absolute Uri or an enum, a setting each; a list or a part of its own is a record of its own, under a section of its own");
                continue;
            }
            // The environment spells each : as __, so a name holding __ is another record's key there (Acme's Auth__Key is Acme:Auth's Key).
            if (primary.Parameters.FirstOrDefault(p => p.Name.Contains("__")) is { } spelled)
            {
                Report($"its {spelled.Name} holds __, which the environment reads as ':', so {section}__{spelled.Name} would set {section}:{spelled.Name.Replace("__", ":")}, "
                    + "another record's key. Fix: name it without __; a part of its own is a record of its own, under its own section");
                continue;
            }
            // The configuration reads a key whatever its case, so two parameters told apart by case are one setting read twice.
            if (primary.Parameters.GroupBy(p => p.Name, StringComparer.OrdinalIgnoreCase).FirstOrDefault(g => g.Count() > 1) is { } twice)
            {
                Report($"its {string.Join(" and ", twice.Select(p => p.Name))} are one key, {section}:{twice.Key}, since the configuration reads a key whatever its case: "
                    + "one would print or quote what the other keeps secret. Fix: one parameter per key; name each setting once");
                continue;
            }
            var members = primary.Parameters.Select(p => new SettingModel(p, Converted(p),
                Required: p.Type.NullableAnnotation != NullableAnnotation.Annotated && p.Type.OriginalDefinition.SpecialType != SpecialType.System_Nullable_T && !p.HasExplicitDefaultValue,
                Secret: type.GetMembers(p.Name).OfType<IPropertySymbol>().Any(m => MarkedSecret(type, m)),
                Fallback: p.HasExplicitDefaultValue ? Fallback(p, Converted(p)) : null)).ToList();
            // Only a null default of a parameter that may be null leaves a secret out: a struct's default, or null! on text, is a value.
            if (members.FirstOrDefault(m => m.Secret && m.Parameter.HasExplicitDefaultValue
                && !(m.Parameter.ExplicitDefaultValue is null && (m.Parameter.Type.NullableAnnotation == NullableAnnotation.Annotated
                    || m.Parameter.Type.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T))) is { } defaulted)
            {
                Report($"its {defaulted.Parameter.Name} is a [Secret] with a default, written into the source and the assembly, and used wherever the deployment "
                    + $"doesn't set it. Fix: no default for a secret; {defaulted.Parameter.Type.WithNullableAnnotation(NullableAnnotation.Annotated).ToDisplayString()} "
                    + $"{defaulted.Parameter.Name} where the app can do without one");
                continue;
            }
            if (members.FirstOrDefault(m => m.Secret) is { } held)
            {
                if (!type.DeclaringSyntaxReferences.Any(r => r.GetSyntax() is RecordDeclarationSyntax d && d.Modifiers.Any(SyntaxKind.PartialKeyword)))
                {
                    Report($"its {held.Parameter.Name} is a [Secret], and a record's ToString prints every member it has, so it would print the secret. Fix: declare it "
                        + $"partial, {type.DeclaredAccessibility.ToString().ToLowerInvariant()} sealed partial record {type.Name}: the build writes how it prints, the secret left out");
                    continue;
                }
                if (type.GetMembers().OfType<IMethodSymbol>().FirstOrDefault(m => !m.IsImplicitlyDeclared && m.Name is "ToString" or "PrintMembers") is { } printing)
                {
                    Report($"its {held.Parameter.Name} is a [Secret], and its own {printing.Name} prints it as it chooses, where the build writes how it prints with the "
                        + $"secret left out. Fix: remove {printing.Name}; the record prints as the compiler's does, {held.Parameter.Name} as [secret]");
                    continue;
                }
            }
            if (adapter is not null && (role != Role.Adapter || !adapters.Any(a => SymbolEqualityComparer.Default.Equals(a.Adapter, adapter))))
            {
                Report($"its Adapter, {adapter.Name}, isn't an adapter of this project, so nothing says whether it's chosen. Fix: name the adapter of this Adapter project "
                    + "that takes it (Adapter = typeof(<YourAdapter>)), whose port's setting decides whether the record is needed; leave Adapter out where it always is");
                continue;
            }
            if (keyOf is not null && !keyOf.GetAttributes().Any(a => a.AttributeClass?.ToDisplayString() == "Levee.Http.ProviderAttribute"))
            {
                Report($"its KeyOf, {keyOf.Name}, isn't a typed provider client, so no provider's sends carry it. Fix: name the provider whose key it is, "
                    + "KeyOf = typeof(<YourProviderApi>), the class marked [Provider(\"<your_provider>\")]; leave KeyOf out where it isn't a vendor's key");
                continue;
            }
            found.Add(new SettingsModel(type, section, members, adapter, keyOf));
        }
        var kept = new List<SettingsModel>();
        foreach (var group in found.GroupBy(s => s.Section, StringComparer.OrdinalIgnoreCase))
        {
            foreach (var record in group)
            {
                // A provider's key shares its section with the provider's other settings, so its key stays where a deployment sets
                // it: one ordinary record and one key record per provider, no key both's.
                var before = kept.Where(k => string.Equals(k.Section, record.Section, StringComparison.OrdinalIgnoreCase)).ToList();
                var shared = before.Count == 0 ? null
                    : before.Count == 1 && (before[0].KeyOf is null) != (record.KeyOf is null) ? before[0].Members.Select(m => m.Parameter.Name)
                        .FirstOrDefault(n => record.Members.Any(m => string.Equals(m.Parameter.Name, n, StringComparison.OrdinalIgnoreCase))) is { } both
                        ? $"its section, {record.Section}, is {before[0].Type.Name}'s too, and so is its key {record.Section}:{both}: one key would be two records' to say. "
                            + "Fix: the key in one of them, its own"
                        : null
                    : $"its section, {record.Section}, is {before[0].Type.Name}'s too, so one key would be two records' to say. Fix: one record per section; give this one a "
                        + "section of its own (a provider's key, KeyOf = typeof(<YourProviderApi>), shares its provider's settings' section)";
                if (shared is not null)
                {
                    context.ReportDiagnostic(Diagnostic.Create(Descriptors.MalformedSettings, record.Type.Locations.FirstOrDefault() ?? Location.None, record.Type.ToDisplayString(), shared));
                    continue;
                }
                kept.Add(record);
            }
        }
        return kept;
    }

    /// <summary>What one setting's text converts to, as <c>BoundSettings</c> converts it.</summary>
    private static bool Settable(ITypeSymbol type) =>
        type.TypeKind == TypeKind.Enum
        || type.SpecialType is SpecialType.System_String or SpecialType.System_Boolean or SpecialType.System_Int32 or SpecialType.System_Int64
            or SpecialType.System_Double or SpecialType.System_Decimal
        || type.ToDisplayString() is "System.Uri" or "System.TimeSpan" or "System.Guid";

    /// <summary>A parameter's default, written as an expression of its own type.</summary>
    private static string Fallback(IParameterSymbol parameter, ITypeSymbol converted)
    {
        var value = parameter.ExplicitDefaultValue;
        var type = converted.ToDisplayString(Global);
        return value switch
        {
            null when converted.IsValueType && parameter.Type.OriginalDefinition.SpecialType != SpecialType.System_Nullable_T => $"default({type})",
            null => "null",
            string text => Literal(text),
            bool b => b ? "true" : "false",
            _ when converted.TypeKind == TypeKind.Enum => $"({type})({Convert.ToString(value, CultureInfo.InvariantCulture)})",
            long l => l.ToString(CultureInfo.InvariantCulture) + "L",
            double d when double.IsNaN(d) => "double.NaN",
            double d when double.IsPositiveInfinity(d) => "double.PositiveInfinity",
            double d when double.IsNegativeInfinity(d) => "double.NegativeInfinity",
            double d => d.ToString("R", CultureInfo.InvariantCulture) + "d",
            decimal m => m.ToString(CultureInfo.InvariantCulture) + "m",
            _ => Convert.ToString(value, CultureInfo.InvariantCulture)!,
        };
    }

    /// <summary>The assembly's word on its settings: each record's section and its secrets' names, for LEVEE037 wherever it's composed.</summary>
    private static void PublishSettings(StringBuilder source, List<SettingsModel> settings)
    {
        foreach (var s in settings)
        {
            var secrets = s.Members.Where(m => m.Secret).Select(m => Literal(m.Parameter.Name));
            source.AppendLine($"[assembly: global::Levee.LeveeSettings({string.Join(", ", new[] { Literal(s.Section) }.Concat(secrets))})]");
        }
    }

    /// <summary>The registration's binding of every record, an adapter's bound only where its port's setting chose that adapter.</summary>
    private static void BindSettings(StringBuilder source, List<SettingsModel> settings, List<AdapterModel> adapters)
    {
        source.AppendLine("            global::Levee.SettingsBinding.Add(services, configuration,");
        for (var i = 0; i < settings.Count; i++)
        {
            var s = settings[i];
            var type = s.Type.ToDisplayString(Global);
            var members = string.Join(", ", s.Members.Select(m => $"new global::Levee.Setting({Literal(m.Parameter.Name)}, typeof({m.Converted.ToDisplayString(Global)}), "
                + $"{(m.Required ? "true" : "false")}, {(m.Secret ? "true" : "false")}{(m.Fallback is { } f ? $", {f}" : "")})"));
            var make = string.Join(", ", s.Members.Select((m, at) => $"({m.Parameter.Type.ToDisplayString(Argument)})v[{at}]{(m.Parameter.Type.NullableAnnotation == NullableAnnotation.Annotated || m.Parameter.Type.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T ? "" : "!")}"));
            var conditions = s.Adapter is null ? [] : adapters.Where(a => SymbolEqualityComparer.Default.Equals(a.Adapter, s.Adapter)).Select(Chooses).ToList();
            var chosen = conditions.Count > 0 && conditions.All(c => c is not null) ? $", chosen: {string.Join(" || ", conditions)}" : "";
            var keyOf = s.KeyOf is { } provider ? $" {{ KeyOf = typeof({provider.ToDisplayString(Global)}) }}" : "";
            source.AppendLine($"                new global::Levee.SettingsRecord(typeof({type}), {Literal(s.Section)}, new global::Levee.Setting[] {{ {members} }}, "
                + $"static v => new {type}({make}){chosen}){keyOf}{(i == settings.Count - 1 ? ");" : ",")}");
        }
    }

    /// <summary>Whether the port's setting names the adapter, unset naming none; null for an adapter no setting chooses.</summary>
    private static string? Chooses(AdapterModel a) =>
        a.Name is not null && Known.IsMany(a.Port) ? Offered(a)
        : a.Name is not null && Known.SelectedBy(a.Port) is { Length: > 0 } setting
            ? $"global::Levee.PortSelection.Chooses(configuration, {Literal(setting)}, {Literal(a.Name)}, {(Known.DefaultAdapter(a.Port) is { } fallback ? Literal(fallback) : "null")})"
            : null;

    /// <summary>How each record that holds a secret prints: as the compiler would, each secret written as [secret].</summary>
    private static void PrintSettings(SourceProductionContext context, List<SettingsModel> settings)
    {
        Print(context, "Levee.Settings.g.cs", [.. settings.Where(s => s.Members.Any(m => m.Secret))
            .Select(s => (s.Type, (IReadOnlyList<(string, bool)>)[.. s.Members.Select(m => (m.Parameter.Name, m.Secret))]))]);
    }

    /// <summary>A record's printing: each member as the compiler writes it, a secret as [secret].</summary>
    private static void Print(SourceProductionContext context, string hint, List<(INamedTypeSymbol Type, IReadOnlyList<(string Name, bool Secret)> Members)> printed)
    {
        if (printed.Count == 0)
        {
            return;
        }
        var source = new StringBuilder().AppendLine("// <auto-generated/>").AppendLine("#nullable enable");
        foreach (var (type, members) in printed)
        {
            var ns = type.ContainingNamespace.IsGlobalNamespace ? null : type.ContainingNamespace.ToDisplayString(Global).Replace("global::", "");
            var indent = ns is null ? "" : "    ";
            if (ns is not null)
            {
                source.AppendLine($"namespace {ns}").AppendLine("{");
            }
            source.AppendLine($"{indent}partial record {(SyntaxFacts.GetKeywordKind(type.Name) == SyntaxKind.None ? type.Name : "@" + type.Name)}").AppendLine($"{indent}{{")
                .AppendLine($"{indent}    private bool PrintMembers(global::System.Text.StringBuilder builder)").AppendLine($"{indent}    {{");
            for (var i = 0; i < members.Count; i++)
            {
                var (member, secret) = members[i];
                var name = SyntaxFacts.GetKeywordKind(member) == SyntaxKind.None ? member : "@" + member;
                var label = (i == 0 ? "" : ", ") + member + " = ";
                source.AppendLine(secret
                    ? $"{indent}        builder.Append({Literal(label + "[secret]")});"
                    : $"{indent}        builder.Append({Literal(label)}).Append((object?)this.{name});");
            }
            source.AppendLine($"{indent}        return true;").AppendLine($"{indent}    }}").AppendLine($"{indent}}}");
            if (ns is not null)
            {
                source.AppendLine("}");
            }
        }
        context.AddSource(hint, source.ToString());
    }

    /// <summary>
    /// Every section the root composes, its own and its references': two records under one section would each read the
    /// other's keys. Its own were checked against each other where they're declared.
    /// </summary>
    private static void DuplicateSections(SourceProductionContext context, Compilation compilation, List<SettingsModel> own)
    {
        var all = own.Select(s => (s.Section, Of: s.Type.ToDisplayString(), Assembly: compilation.AssemblyName ?? ""))
            .Concat(compilation.SourceModule.ReferencedAssemblySymbols.Where(a => Roles.Of(a) != Role.None)
                .SelectMany(a => a.GetAttributes().Where(x => x.AttributeClass?.ToDisplayString() == "Levee.LeveeSettingsAttribute")
                    .Select(x => (Section: x.ConstructorArguments.FirstOrDefault().Value as string ?? "", Of: a.Name, Assembly: a.Name))));
        foreach (var group in all.GroupBy(s => s.Section, StringComparer.OrdinalIgnoreCase).Where(g => g.Select(s => s.Assembly).Distinct().Count() > 1))
        {
            var first = group.First();
            context.ReportDiagnostic(Diagnostic.Create(Descriptors.MalformedSettings, Location.None, first.Of,
                $"its section, {group.Key}, is read by a record of {string.Join(" and ", group.Skip(1).Select(s => s.Assembly).Distinct())} too, so one key would be two "
                + "records' to say. Fix: one record per section; give each a section of its own"));
        }
    }

    /// <summary>
    /// A port chosen by a key that's a secret of a settings record: the port's refusal quotes the value it was set to, so the
    /// key would be a secret in one place and quoted in another. The keys are compared as the configuration reads them, whatever their case.
    /// </summary>
    private static void PortsOnSecrets(SourceProductionContext context, Compilation compilation, List<SettingsModel> own)
    {
        var secrets = new HashSet<string>(own.SelectMany(s => s.Members.Where(m => m.Secret).Select(m => $"{s.Section}:{m.Parameter.Name}"))
            .Concat(compilation.SourceModule.ReferencedAssemblySymbols.SelectMany(a => a.GetAttributes())
                .Where(a => a.AttributeClass?.ToDisplayString() == "Levee.LeveeSettingsAttribute" && a.ConstructorArguments.Length == 2)
                .SelectMany(a => a.ConstructorArguments[1].Values.Select(v => $"{a.ConstructorArguments[0].Value}:{v.Value}"))), StringComparer.OrdinalIgnoreCase);
        var ports = AllTypes(compilation.Assembly.GlobalNamespace)
            .Concat(compilation.SourceModule.ReferencedAssemblySymbols.Where(a => Roles.Of(a) == Role.Application).SelectMany(a => AllTypes(a.GlobalNamespace)))
            .Where(Known.IsPort);
        foreach (var port in ports)
        {
            if (Known.SelectedBy(port) is { } setting && secrets.Contains(setting))
            {
                context.ReportDiagnostic(Diagnostic.Create(Descriptors.PortOnSecret, port.Locations.FirstOrDefault() ?? Location.None, port.ToDisplayString(), setting));
            }
        }
    }
}
