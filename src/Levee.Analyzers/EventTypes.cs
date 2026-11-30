using System.Text;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Operations;

namespace Levee.Analyzers;

/// <summary>
/// An <c>HxEvent</c> a web declares, read the one way the generator writes it into TypeScript and LEVEE035 holds it: a static
/// field or property of Levee.Web's <c>HxEvent</c> or <c>HxEvent&lt;TDetail&gt;</c>, made from its name as a constant, its
/// detail a record of what TypeScript reads as it's sent (camelCase, as <c>Response.Trigger</c> serializes it).
/// </summary>
internal static class EventTypes
{
    public const string HxEvent = "Levee.Web.HxEvent";

    public const string HxEventOfT = "Levee.Web.HxEvent`1";

    /// <summary>The assembly metadata a project's generator writes its own events' TypeScript into, which a web referencing it reads.</summary>
    public const string MetadataKey = "Levee.Web.HxEvents";

    private static readonly Regex Name = new("^[A-Za-z][A-Za-z0-9_.:-]*$", RegexOptions.CultureInvariant);

    /// <summary>A declared event: its name and its <c>CustomEvent</c>'s TypeScript, or the problem that keeps it from being written.</summary>
    public sealed record Declared(string Field, string? Name, string? Type, string? Problem);

    public static bool IsEvent(ITypeSymbol? type) =>
        type is INamedTypeSymbol { ContainingNamespace: { Name: "Web", ContainingNamespace: { Name: "Levee", ContainingNamespace.IsGlobalNamespace: true } } } named
        && named.Name == "HxEvent" && named.Arity <= 1;

    /// <summary>The event <paramref name="member"/> declares, or null when it declares none.</summary>
    public static Declared? Read(ISymbol member, IOperation? initializer)
    {
        var type = member switch
        {
            IFieldSymbol { IsStatic: true } field => field.Type,
            IPropertySymbol { IsStatic: true } property => property.Type,
            _ => null,
        };
        if (!IsEvent(type))
        {
            return null;
        }
        var declared = $"{member.ContainingType.ToDisplayString()}.{member.Name}";
        var made = Unwrapped(initializer);
        var name = made is IObjectCreationOperation { Arguments.Length: 1 } creation && creation.Arguments[0].Value.ConstantValue is { HasValue: true, Value: string text }
            ? text
            : null;
        if (name is null)
        {
            return new Declared(declared, null, null, "it isn't made from its name as a constant (= new(\"note-saved\"))");
        }
        if (!Name.IsMatch(name))
        {
            return new Declared(declared, name, null, $"'{name}' isn't an event's name (a letter, then letters, digits and -_.:)");
        }
        var named = (INamedTypeSymbol)type!;
        if (named.Arity == 0)
        {
            return new Declared(declared, name, "CustomEvent<{ readonly value: null }>", null);
        }
        var detail = named.TypeArguments[0];
        if (!IsRecord(detail))
        {
            return new Declared(declared, name, null,
                $"its detail, {Display(detail)}, isn't a record: htmx hands an element a detail that isn't an object as {{ value }}, so a detail is a record of its own");
        }
        var problem = new StringBuilder();
        var ts = Ts(detail, new HashSet<ITypeSymbol>(SymbolEqualityComparer.Default), problem, top: true);
        return problem.Length > 0 ? new Declared(declared, name, null, problem.ToString()) : new Declared(declared, name, $"CustomEvent<{ts}>", null);
    }

    private static IOperation? Unwrapped(IOperation? operation)
    {
        while (operation is IFieldInitializerOperation or IPropertyInitializerOperation or IConversionOperation)
        {
            operation = operation switch
            {
                IFieldInitializerOperation f => f.Value,
                IPropertyInitializerOperation p => p.Value,
                IConversionOperation c => c.Operand,
                _ => operation,
            };
        }
        return operation;
    }

    /// <summary>A C# type as TypeScript reads what System.Text.Json writes of it; a problem said in <paramref name="problem"/> otherwise.</summary>
    private static string Ts(ITypeSymbol type, HashSet<ITypeSymbol> seen, StringBuilder problem, bool top = false)
    {
        if (type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullable)
        {
            return $"{Ts(nullable.TypeArguments[0], seen, problem)} | null";
        }
        var nullableReference = !top && type.IsReferenceType && type.NullableAnnotation == NullableAnnotation.Annotated;
        var ts = NotNull(type.WithNullableAnnotation(NullableAnnotation.NotAnnotated), seen, problem);
        return nullableReference ? $"{ts} | null" : ts;
    }

    private static string NotNull(ITypeSymbol type, HashSet<ITypeSymbol> seen, StringBuilder problem)
    {
        switch (type.SpecialType)
        {
            case SpecialType.System_String:
            case SpecialType.System_DateTime:
                return "string";
            case SpecialType.System_Boolean:
                return "boolean";
            case SpecialType.System_Byte or SpecialType.System_SByte or SpecialType.System_Int16 or SpecialType.System_UInt16 or SpecialType.System_Int32
                or SpecialType.System_UInt32 or SpecialType.System_Int64 or SpecialType.System_UInt64 or SpecialType.System_Single or SpecialType.System_Double
                or SpecialType.System_Decimal:
                return "number";
        }
        var full = type.OriginalDefinition.ToDisplayString();
        switch (full)
        {
            case "System.Guid" or "System.DateTimeOffset" or "System.DateOnly" or "System.TimeOnly":
                return "string";
        }
        if (type is IArrayTypeSymbol array)
        {
            return List(Ts(array.ElementType, seen, problem));
        }
        if (type is INamedTypeSymbol { IsGenericType: true, TypeArguments.Length: 1 } list
            && full is "System.Collections.Generic.IReadOnlyList<T>" or "System.Collections.Generic.IReadOnlyCollection<T>" or "System.Collections.Generic.IEnumerable<T>"
                or "System.Collections.Generic.List<T>" or "System.Collections.Generic.IList<T>" or "System.Collections.Generic.ICollection<T>"
                or "System.Collections.Immutable.ImmutableArray<T>")
        {
            return List(Ts(list.TypeArguments[0], seen, problem));
        }
        if (IsRecord(type))
        {
            if (!seen.Add(type))
            {
                Say(problem, $"{Display(type)} holds itself, which no JSON ends");
                return "unknown";
            }
            var members = new List<string>();
            foreach (var property in type.GetMembers().OfType<IPropertySymbol>())
            {
                if (property.IsStatic || property.DeclaredAccessibility != Accessibility.Public || property.GetMethod is null || property.IsIndexer
                    || property.GetAttributes().Any(a => a.AttributeClass?.ToDisplayString() == "System.Text.Json.Serialization.JsonIgnoreAttribute"))
                {
                    continue;
                }
                var json = property.GetAttributes().FirstOrDefault(a => a.AttributeClass?.ToDisplayString() == "System.Text.Json.Serialization.JsonPropertyNameAttribute")
                    ?.ConstructorArguments.FirstOrDefault().Value as string ?? Camel(property.Name);
                if (json is "target" or "elt")
                {
                    Say(problem, $"{Display(type)}.{property.Name} is sent as '{json}', which htmx takes for itself (the element it fires on)");
                    continue;
                }
                members.Add($"readonly {Quoted(json)}: {Ts(property.Type, seen, problem)}");
            }
            seen.Remove(type);
            return members.Count == 0 ? "{}" : "{ " + string.Join("; ", members) + " }";
        }
        Say(problem, $"{Display(type)} isn't what TypeScript reads as it's sent (text, a number, true or false, a list, a record of the same)");
        return "unknown";
    }

    private static string List(string item) => item.Contains("|") ? $"readonly ({item})[]" : $"readonly {item}[]";

    private static bool IsRecord(ITypeSymbol type) => type is INamedTypeSymbol { IsRecord: true, TypeKind: TypeKind.Class or TypeKind.Struct };

    private static void Say(StringBuilder problem, string said)
    {
        if (problem.Length > 0)
        {
            problem.Append("; ");
        }
        problem.Append(said);
    }

    private static string Display(ITypeSymbol type) => type.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat);

    /// <summary>A property name as System.Text.Json's camelCase policy writes it: its leading capitals lowered, but the last before a lowercase letter.</summary>
    internal static string Camel(string name)
    {
        if (name.Length == 0 || !char.IsUpper(name[0]))
        {
            return name;
        }
        var chars = name.ToCharArray();
        for (var i = 0; i < chars.Length; i++)
        {
            if (i == 1 && !char.IsUpper(chars[i]))
            {
                break;
            }
            var next = i + 1 < chars.Length;
            if (i > 0 && next && !char.IsUpper(chars[i + 1]))
            {
                if (chars[i + 1] == ' ')
                {
                    chars[i] = char.ToLowerInvariant(chars[i]);
                }
                break;
            }
            chars[i] = char.ToLowerInvariant(chars[i]);
        }
        return new string(chars);
    }

    private static string Quoted(string name) =>
        Regex.IsMatch(name, "^[A-Za-z_$][A-Za-z0-9_$]*$") ? name : "'" + name.Replace("\\", "\\\\").Replace("'", "\\'") + "'";

    /// <summary>The <c>events.d.ts</c> a web's build writes: its events and its shared Web projects', each named once, for every element and the document.</summary>
    public static string DeclarationFile(IEnumerable<(string Name, string Type, string Field)> events)
    {
        var text = new StringBuilder()
            .AppendLine("// Written by Levee.Web's build from the HxEvent declarations of this web and its shared Web projects: never edited, never committed.")
            .AppendLine("export {};")
            .AppendLine()
            .AppendLine("interface LeveeWebEvents {");
        foreach (var (name, type, field) in events)
        {
            text.AppendLine($"  // {field}").AppendLine($"  '{name}': {type};");
        }
        return text
            .AppendLine("}")
            .AppendLine()
            .AppendLine("declare global {")
            .AppendLine("  // eslint-disable-next-line @typescript-eslint/no-empty-object-type")
            .AppendLine("  interface DocumentEventMap extends LeveeWebEvents {}")
            .AppendLine("  // eslint-disable-next-line @typescript-eslint/no-empty-object-type")
            .AppendLine("  interface HTMLElementEventMap extends LeveeWebEvents {}")
            .AppendLine("}")
            .ToString();
    }
}
