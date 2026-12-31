using System.Globalization;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Levee.Analyzers;

public sealed partial class OperationGenerator
{
    private const string SignedInAttribute = "Levee.SignedInAttribute";

    /// <summary>The claims Levee's identity provider issues (<c>LeveeClaims</c>), read by the mapping alone.</summary>
    private const string SubjectClaim = "sub";
    private const string CallerClaim = "levee_caller";
    private const string ScopeClaim = "levee_scope";
    private const string AccessClaim = "levee_access";
    private const string ClientClaim = "levee_client";
    private const string ParentClaim = "levee_parent";
    private const string HolderClaim = "levee_holder";
    private const string HeldContract = "Levee.IHeldPrincipal";
    private const string AccessLimited = "Levee.IAccessLimitedPrincipal";
    private const string Delegated = "Levee.IDelegatePrincipal";
    private const string StaffDelegated = "Levee.IStaffDelegatePrincipal";
    private const string ParentDelegated = "Levee.IParentDelegatePrincipal";

    private const string SessionClaim = "sid";

    /// <summary>
    /// Each kind of caller, as its claim writes it, the parameters its record's constructor takes, the interfaces it is and those
    /// it mustn't be, and its shape, its visibility <c>{1}</c>. A credential's kinds carry the access words it was issued, in the
    /// record's own positional Access; a guest is no credential's, so it carries none. A kind someone signs into (a person, staff,
    /// a guest) may take the sign-in's session id too; a client, the holder a key was issued for.
    /// </summary>
    private static readonly (int Kind, string Name, string Claim, string[] Parameters, string[] Interfaces, string[] Never, bool Session, string Shape)[] Callers =
    [
        (0, "Person", "person", ["Subject"], ["Levee.IMemberPrincipal"], [ParentDelegated], true, "{1} sealed record {0}(string Subject) : Principal(Subject), IMemberPrincipal;"),
        (1, "Client", "client", ["Subject", "ScopeKey", "Access"], ["Levee.IScopedPrincipal", AccessLimited], [ParentDelegated], false,
            "{1} sealed record {0}(string Subject, string ScopeKey, IReadOnlySet<string> Access) : Principal(Subject), IScopedPrincipal, IAccessLimitedPrincipal;"),
        (2, "Platform", "platform", ["Subject", "Access"], [AccessLimited], [ParentDelegated], false,
            "internal sealed record {0}(string Subject, IReadOnlySet<string> Access) : Principal(Subject), IAccessLimitedPrincipal;"),
        (3, "Guest", "guest", ["Subject", "ScopeKey"], ["Levee.IGuestPrincipal"], [ParentDelegated], true,
            "{1} sealed record {0}(string Subject, string ScopeKey) : Principal(Subject), IGuestPrincipal;"),
        (4, "Delegate", "delegate", ["Subject", "ScopeKey", "Client", "Access"], [Delegated], [ParentDelegated], false,
            "{1} sealed record {0}(string Subject, string ScopeKey, string Client, IReadOnlySet<string> Access) : Principal(Subject), IDelegatePrincipal;"),
        // Staff hold no membership and no credential's scope: what they reach is the access policy's alone.
        (5, "Staff", "staff", ["Subject"], [], ["Levee.IMemberPrincipal", "Levee.IScopedPrincipal", "Levee.IParentScopedPrincipal", AccessLimited, Delegated, ParentDelegated], true,
            "{1} sealed record {0}(string Subject) : Principal(Subject) {{ public override SubjectKind Kind => SubjectKind.Operator; }}"),
        // Held to its parent's partitions by the database as each call's unit of work opens, never bound to one scope key.
        (6, "ParentClient", "parent_client", ["Subject", "ParentKey", "Access"], ["Levee.IParentScopedPrincipal", AccessLimited],
            ["Levee.IScopedPrincipal", "Levee.IMemberPrincipal", Delegated, ParentDelegated], false,
            "{1} sealed record {0}(string Subject, string ParentKey, IReadOnlySet<string> Access) : Principal(Subject), IParentScopedPrincipal, IAccessLimitedPrincipal;"),
        // Staff's, through a client they connected: no membership and no scope, held to the words they selected and to its connection.
        (7, "StaffDelegate", "staff_delegate", ["Subject", "Client", "Access"], [StaffDelegated],
            ["Levee.IMemberPrincipal", "Levee.IScopedPrincipal", "Levee.IParentScopedPrincipal", Delegated, ParentDelegated], false,
            "{1} sealed record {0}(string Subject, string Client, IReadOnlySet<string> Access) : Principal(Subject), IStaffDelegatePrincipal {{ public override SubjectKind Kind => SubjectKind.Operator; }}"),
        // A member's, through a client they consented to at a parent: every partition under it and its own level, each call held by
        // the database to their membership of it, never one scope key and never read by its credential alone.
        (8, "ParentDelegate", "parent_delegate", ["Subject", "ParentKey", "Client", "Access"], [ParentDelegated],
            ["Levee.IScopedPrincipal", "Levee.IParentScopedPrincipal", Delegated, StaffDelegated], false,
            "{1} sealed record {0}(string Subject, string ParentKey, string Client, IReadOnlySet<string> Access) : Principal(Subject), IParentDelegatePrincipal;"),
    ];

    /// <summary>A client's record taking the holder its key was issued for: an <c>IHeldPrincipal</c> too, as the dispatcher reads it.</summary>
    private const string HeldClientShape =
        "{1} sealed record {0}(string Subject, string ScopeKey, IReadOnlySet<string> Access, string Holder) : Principal(Subject), IScopedPrincipal, IAccessLimitedPrincipal, IHeldPrincipal;";

    /// <summary>Whether <paramref name="caller"/>'s record may take the holder a key was issued for: a client's alone.</summary>
    private static bool Holds((int Kind, string Name, string Claim, string[] Parameters, string[] Interfaces, string[] Never, bool Session, string Shape) caller) =>
        caller.Kind == 1;

    /// <summary>
    /// LEVEE044, and the mapping from a token's claims to the app's principal records marked <c>[SignedIn]</c>:
    /// <c>LeveeSignIn.Principal(user)</c>, where the app composes. One record per kind, of its kind's shape; a token of a kind
    /// with no record, or whose claims don't make one, is no one's (null, answered 401).
    /// </summary>
    private static void SignIn(SourceProductionContext context, Compilation compilation, Role role, List<INamedTypeSymbol> own)
    {
        var marked = own.Select(t => (Type: t, Attribute: t.GetAttributes().FirstOrDefault(a => a.AttributeClass?.ToDisplayString() == SignedInAttribute)))
            .Where(m => m.Attribute is { ConstructorArguments.Length: 1 })
            .Select(m => (m.Type, Kind: m.Attribute!.ConstructorArguments[0].Value is int k ? k : -1, Location: m.Type.Locations.FirstOrDefault() ?? Location.None))
            .ToList();
        if (marked.Count == 0)
        {
            return;
        }
        // A test that composes a Host of its own (no Composition referenced) maps its own, as that Host would.
        var composes = role is Role.Composition or Role.Host
            || (Roles.ComposesTests(role) && !compilation.SourceModule.ReferencedAssemblySymbols.Any(a => Roles.Of(a) == Role.Composition));
        if (!composes)
        {
            foreach (var (type, kind, location) in marked)
            {
                Report(context, location, type, kind, $"it's in a {role} project, and a token is made the app's principal only where the app composes",
                    "declare it in Composition, or in the Host where the app has none");
            }
            return;
        }
        // One assembly holds them, so one mapping knows every kind: a Host beside a Composition that has some keeps none.
        if (role == Role.Host && compilation.SourceModule.ReferencedAssemblySymbols.FirstOrDefault(a => Roles.Of(a) == Role.Composition
                && a.GetTypeByMetadataName("Levee.Generated.LeveeSignIn") is not null) is { } composition)
        {
            foreach (var (type, kind, location) in marked)
            {
                Report(context, location, type, kind, $"{composition.Name} marks the app's signed-in records already, and one mapping reads every token",
                    $"move it to {composition.Name}, beside the others");
            }
            return;
        }
        var mapped = new List<(INamedTypeSymbol Type, int Kind, bool Session, string? Unsigned, bool Held)>();
        foreach (var group in marked.GroupBy(m => m.Kind))
        {
            if (Callers.FirstOrDefault(c => c.Kind == group.Key) is not { Name: not null } caller)
            {
                continue;
            }
            var all = group.ToList();
            if (all.Count > 1)
            {
                foreach (var (type, kind, location) in all)
                {
                    Report(context, location, type, kind, $"so {(all.Count == 2 ? "is" : "are")} {string.Join(" and ", all.Where(a => !SymbolEqualityComparer.Default.Equals(a.Type, type)).Select(a => a.Type.Name))}, and a token is made one principal of each kind",
                        $"mark one record [SignedIn(Caller.{caller.Name})]");
                }
                continue;
            }
            var (only, _, at) = all[0];
            if (Unfit(only, caller, compilation) is { } why)
            {
                Report(context, at, only, group.Key, why, string.Format(System.Globalization.CultureInfo.InvariantCulture, HeldForm(only, caller) ? HeldClientShape : caller.Shape, only.Name,
                    // Composition exposes only its registration (LEVEE014); the Host's are public for its tests, which see none of its internals.
                    role == Role.Composition ? "internal" : "public"));
                continue;
            }
            var session = caller.Session && Constructor(only, [.. caller.Parameters, "SessionId"]);
            mapped.Add((only, group.Key, session, session ? Unsigned(only, [.. caller.Parameters, "SessionId"]) : null, Holds(caller) && Constructor(only, [.. caller.Parameters, "Holder"])));
        }
        if (mapped.Count == 0)
        {
            return;
        }
        var source = new StringBuilder()
            .AppendLine("// <auto-generated/>")
            .AppendLine("#nullable enable")
            .Append(OwnNamespace(compilation, role, out var ownNamespace))
            .AppendLine($"namespace {ownNamespace}")
            .AppendLine("{")
            .AppendLine("    /// <summary>The app's principal, made from a token Levee's identity provider issued, by the records marked [SignedIn].</summary>")
            .AppendLine("    " + Known.GeneratedCode)
            .AppendLine($"    {(role == Role.Composition ? "public" : "internal")} static class LeveeSignIn")
            .AppendLine("    {")
            .AppendLine("        /// <summary>")
            .AppendLine("        /// Who <paramref name=\"user\"/> is: no one signed in is anonymous; a token of a kind the app marks a record for, its claims")
            .AppendLine("        /// each present once, is that record; anything else is null, answered 401.")
            .AppendLine("        /// </summary>")
            .AppendLine("        public static global::Levee.Principal? Principal(global::System.Security.Claims.ClaimsPrincipal user)")
            .AppendLine("        {");
        // Staff and a staff delegate are made of the credential Levee's own authentication validated for the very result mapped,
        // or are no one: never of claims, whatever the Host's claims transformation made of them.
        var staffed = mapped.FirstOrDefault(m => Callers.First(c => c.Kind == m.Kind).Name == "Staff");
        var delegated = mapped.FirstOrDefault(m => Callers.First(c => c.Kind == m.Kind).Name == "StaffDelegate").Type;
        var staff = staffed.Type is not { } staffType ? "null"
            : staffed.Unsigned is { } none ? $"static (s, sid) => new {staffType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat)}(Subject: s, SessionId: {Or("sid", none)})"
            : staffed.Session ? $"static (s, sid) => sid is null ? null : new {staffType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat)}(Subject: s, SessionId: sid)"
            : $"static (s, sid) => new {staffType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat)}(Subject: s)";
        source
            .AppendLine($"            if (global::Levee.LeveeStaffCredential.Validated(user, {staff}, {(delegated is null ? "null" : $"static (s, c, a) => new {delegated.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat)}(Subject: s, Client: c, Access: a)")}, out var validated))")
            .AppendLine("            {")
            .AppendLine("                return validated;")
            .AppendLine("            }")
            .AppendLine("            if (user.Identity?.IsAuthenticated != true)")
            .AppendLine("            {")
            .AppendLine("                return new global::Levee.AnonymousPrincipal();")
            .AppendLine("            }")
            .AppendLine($"            if (Single(user, \"{SubjectClaim}\") is not {{ }} subject)")
            .AppendLine("            {")
            .AppendLine("                return null;")
            .AppendLine("            }")
            .AppendLine($"            var scope = Single(user, \"{ScopeClaim}\");")
            .AppendLine($"            return Single(user, \"{CallerClaim}\") switch")
            .AppendLine("            {");
        foreach (var (type, kind, session, unsigned, holds) in mapped.OrderBy(m => m.Kind))
        {
            var caller = Callers.First(c => c.Kind == kind);
            // Made above, of what was validated: never of claims.
            if (caller.Name is "Staff" or "StaffDelegate")
            {
                continue;
            }
            var name = type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
            var made = string.Join(", ", caller.Parameters.Concat(session ? ["SessionId"] : []).Concat(holds ? ["Holder"] : []).Select(p => p switch
            {
                "Subject" => "Subject: subject", "ScopeKey" => "ScopeKey: scope", "Client" => "Client: client", "ParentKey" => "ParentKey: parent",
                "SessionId" => unsigned is null ? "SessionId: session" : $"SessionId: {Or($"Single(user, \"{SessionClaim}\")", unsigned)}", "Holder" => "Holder: holder", _ => "Access: access",
            }));
            // A guest's scope is its own partition, its subject: a token claiming any other is no one's.
            var held = caller.Name == "Guest" ? $"scope == subject && !Several(user, \"{ScopeClaim}\")"
                : caller.Parameters.Contains("ScopeKey")
                ? $"scope is not null && !Several(user, \"{ScopeClaim}\")"
                : $"!user.HasClaim(c => c.Type == \"{ScopeClaim}\")";
            // Only a parent's client's or a parent's delegate's token names a parent, and it names one alone.
            held += caller.Parameters.Contains("ParentKey") ? $" && Single(user, \"{ParentClaim}\") is {{ }} parent" : $" && !user.HasClaim(c => c.Type == \"{ParentClaim}\")";
            // Only a delegate's token names a client: any other kind's naming one is no one's.
            held += caller.Parameters.Contains("Client") ? $" && Single(user, \"{ClientClaim}\") is {{ }} client" : $" && !user.HasClaim(c => c.Type == \"{ClientClaim}\")";
            held += caller.Parameters.Contains("Access") ? " && Access(user) is { } access" : $" && !user.HasClaim(c => c.Type == \"{AccessClaim}\")";
            // Only a key issued for a holder names one, and only a client's record that takes it is made from one: any other is no one's,
            // never a caller its key's holder no longer holds.
            held += holds ? " && Holder(user) is { } holder" : $" && !user.HasClaim(c => c.Type == \"{HolderClaim}\")";
            // A token from before the provider issued one has none: no one's for a record that requires it, until its next refresh; a
            // record whose SessionId defaults to none is made holding none, never of one named blank or twice.
            held += !session ? ""
                : unsigned is null ? $" && Single(user, \"{SessionClaim}\") is {{ }} session"
                : $" && (user.FindFirst(\"{SessionClaim}\") is null || Single(user, \"{SessionClaim}\") is not null)";
            source.AppendLine($"                \"{caller.Claim}\" when {held} => new {name}({made}),");
        }
        source.AppendLine("                _ => null,")
            .AppendLine("            };")
            .AppendLine("        }")
            .AppendLine()
            .AppendLine("        // A claim present once, not blank: one present twice is refused, never one of them chosen.")
            .AppendLine("        private static string? Single(global::System.Security.Claims.ClaimsPrincipal user, string type) =>")
            .AppendLine("            !Several(user, type) && user.FindFirst(type)?.Value is { } value && !string.IsNullOrWhiteSpace(value) ? value : null;")
            .AppendLine()
            .AppendLine("        // A credential's access words, immutable and in one order; none is no one's: a credential is issued for something.")
            .AppendLine("        private static global::System.Collections.Generic.IReadOnlySet<string>? Access(global::System.Security.Claims.ClaimsPrincipal user)")
            .AppendLine("        {")
            .AppendLine($"            var words = global::System.Linq.Enumerable.ToArray(global::System.Linq.Enumerable.Select(user.FindAll(\"{AccessClaim}\"), c => c.Value));")
            .AppendLine("            return words.Length == 0 || global::System.Linq.Enumerable.Any(words, string.IsNullOrWhiteSpace)")
            .AppendLine("                ? null")
            .AppendLine("                : global::System.Collections.Immutable.ImmutableSortedSet.Create(global::System.StringComparer.Ordinal, words);")
            .AppendLine("        }")
            .AppendLine()
            .AppendLine("        // A key's holder: none where it names none, one named once and not blank, and anything else no one's.")
            .AppendLine("        private static string? Holder(global::System.Security.Claims.ClaimsPrincipal user) =>")
            .AppendLine($"            user.HasClaim(c => c.Type == \"{HolderClaim}\") ? Single(user, \"{HolderClaim}\") : \"\";")
            .AppendLine()
            .AppendLine("        private static bool Several(global::System.Security.Claims.ClaimsPrincipal user, string type) =>")
            .AppendLine("            global::System.Linq.Enumerable.Count(user.FindAll(type)) > 1;")
            .AppendLine("    }")
            .AppendLine("}");
        context.AddSource("Levee.SignIn.g.cs", source.ToString());
    }

    /// <summary>
    /// Whether LEVEE044 takes <paramref name="type"/>, marked of <paramref name="kind"/>: LEVEE178's and LEVEE180's Fix is then
    /// the mark alone. A record read from a reference shows no syntax to say its properties are its positional ones; LEVEE044
    /// judges that where it's marked.
    /// </summary>
    internal static bool Fits(INamedTypeSymbol type, int kind, Compilation compilation) =>
        Unfit(type, Callers.First(c => c.Kind == kind), compilation, held: !type.DeclaringSyntaxReferences.IsEmpty) is null;

    /// <summary>Whether a client's record is, or means to be, held: it takes a holder, or is an <c>IHeldPrincipal</c>.</summary>
    private static bool HeldForm(INamedTypeSymbol type, (int Kind, string Name, string Claim, string[] Parameters, string[] Interfaces, string[] Never, bool Session, string Shape) caller) =>
        Holds(caller) && (Constructor(type, [.. caller.Parameters, "Holder"]) || type.AllInterfaces.Any(a => a.ToDisplayString() == HeldContract));

    /// <summary>A record of <paramref name="kind"/>'s shape, unmarked: <c>{visibility} sealed record {name}(...) : Principal(Subject), ...;</c></summary>
    internal static string ShapeOf(int kind, string name, string visibility) => string.Format(CultureInfo.InvariantCulture, Callers.First(c => c.Kind == kind).Shape, name, visibility);

    /// <summary>Why <paramref name="type"/> can't be made from a token of its kind; null when it can.</summary>

    private static string? Unfit(INamedTypeSymbol type, (int Kind, string Name, string Claim, string[] Parameters, string[] Interfaces, string[] Never, bool Session, string Shape) caller,
        Compilation compilation, bool held = true)
    {
        if (!type.IsSealed || type.IsGenericType || !Derives(type, "Levee.Principal"))
        {
            return "it isn't a principal the mapping can make: a sealed record deriving from Principal";
        }
        if (caller.Interfaces.FirstOrDefault(i => !type.AllInterfaces.Any(a => a.ToDisplayString() == i)) is { } missing)
        {
            return $"it isn't an {missing.Substring("Levee.".Length)}";
        }
        if (caller.Never.FirstOrDefault(i => type.AllInterfaces.Any(a => a.ToDisplayString() == i)) is { } never)
        {
            return caller.Name == "Staff"
                ? $"it's an {never.Substring("Levee.".Length)}, and staff hold no membership and no credential's scope: the access policy grants them what they reach"
                : caller.Name == "StaffDelegate"
                ? $"it's an {never.Substring("Levee.".Length)}, and a client staff connected holds no membership and no scope: the access policy grants staff what they reach, within the words they selected"
                : caller.Name == "ParentDelegate"
                ? $"it's an {never.Substring("Levee.".Length)}, and a client a member consented to at a parent acts in each partition under it that a call names, held to their membership there, never one scope key or the parent's own credential"
                : caller.Name == "Delegate"
                ? $"it's an {never.Substring("Levee.".Length)}, and a client a member consented to in a partition is held to that one partition"
                : caller.Name is "Person" or "Client" or "Platform" or "Guest"
                ? $"it's an {never.Substring("Levee.".Length)}, which only a token a member consented to at a parent is made of"
                : $"it's an {never.Substring("Levee.".Length)}, and a parent's client is held to its parent's partitions, never one scope key, a membership or a member's consent";
        }
        var heldForm = Holds(caller) && Constructor(type, [.. caller.Parameters, "Holder"]);
        if (!Constructor(type, caller.Parameters) && !(caller.Session && Constructor(type, [.. caller.Parameters, "SessionId"])) && !heldForm)
        {
            return $"it has no constructor taking {Taking(caller.Parameters, caller.Session ? "SessionId" : Holds(caller) ? "Holder" : null)}";
        }
        // The holder a key was issued for is the record's own positional Holder: computed, or on a kind no key names one for, it could
        // hold the caller to a holder no key was issued for.
        var isHeld = type.AllInterfaces.Any(a => a.ToDisplayString() == HeldContract);
        if (isHeld != heldForm)
        {
            return !Holds(caller) ? "it's an IHeldPrincipal, and only a key's client is issued for a holder"
                : isHeld ? "it's an IHeldPrincipal with no constructor taking the holder, so its holder isn't the one its key was issued for"
                : "it takes a Holder and isn't an IHeldPrincipal, so the dispatcher wouldn't hold its caller to the holder its key was issued for";
        }
        if (caller.Name is "Staff" or "StaffDelegate" && !Operator(type, compilation))
        {
            return "its Kind isn't SubjectKind.Operator, so what staff do would be recorded as a customer's, and kept in a drain of what customers did";
        }
        return held ? Held(type, heldForm ? [.. caller.Parameters, "Holder"] : caller.Parameters) : null;
    }

    // By name, so a record declaring (ScopeKey, Subject) is made with each where it belongs.
    private static bool Constructor(INamedTypeSymbol type, string[] parameters) => Made(type, parameters) is not null;

    private static IMethodSymbol? Made(INamedTypeSymbol type, string[] parameters) =>
        type.InstanceConstructors.FirstOrDefault(c => c.DeclaredAccessibility is Accessibility.Public or Accessibility.Internal
            && c.Parameters.Length == parameters.Length
            && c.Parameters.All(p => parameters.Contains(p.Name) && (p.Name == "Access" ? IsAccessSet(p.Type) : p.Type.SpecialType == SpecialType.System_String)));

    /// <summary>
    /// The none the constructor taking <paramref name="parameters"/> defaults <c>SessionId</c> to, as C#, where every constructor
    /// taking one defaults it to none (null or blank): what a token naming no sign-in makes the record with. Null where it's
    /// required, or defaults to a sign-in no token named.
    /// </summary>
    private static string? Unsigned(INamedTypeSymbol type, string[] parameters)
    {
        var taking = type.InstanceConstructors.Where(c => c.DeclaredAccessibility is Accessibility.Public or Accessibility.Internal)
            .SelectMany(c => c.Parameters.Where(p => p.Name == "SessionId")).ToList();
        return taking.All(p => p.Type.SpecialType == SpecialType.System_String && p.HasExplicitDefaultValue && string.IsNullOrWhiteSpace(p.ExplicitDefaultValue as string))
            && Made(type, parameters)?.Parameters.First(p => p.Name == "SessionId") is { } made
            ? made.ExplicitDefaultValue is string none ? Microsoft.CodeAnalysis.CSharp.SymbolDisplay.FormatLiteral(none, quote: true) : "null"
            : null;
    }

    private static string Or(string sid, string unsigned) => unsigned == "null" ? sid : $"{sid} ?? {unsigned}";

    private static string Taking(string[] parameters, string? optional)
    {
        string Of(string[] names) => names.Length == 1 ? "the subject alone"
            : string.Join(", ", names.Take(names.Length - 1).Select(Said)) + " and " + Said(names[names.Length - 1]);
        string Said(string name) => name switch { "Subject" => "the subject", "ScopeKey" => "the scope key", "Client" => "the client", "ParentKey" => "the parent key", "SessionId" => "the session id", "Holder" => "the holder", _ => "the access words" };
        string Typed(string[] names) => "(" + string.Join(", ", names.Select(n => (n == "Access" ? "IReadOnlySet<string> " : "string ") + n)) + ")";
        return $"{Of(parameters)}, {Typed(parameters)}" + (optional is null ? "" : $", or {Of([.. parameters, optional])}, {Typed([.. parameters, optional])}");
    }

    /// <summary>
    /// Whether the record's <c>Kind</c> is <c>SubjectKind.Operator</c>, as its nearest override answers it: an expression body, a
    /// getter's, or a getter returning it alone.
    /// </summary>
    private static bool Operator(INamedTypeSymbol type, Compilation compilation)
    {
        for (var t = type; t is not null && t.ToDisplayString() != "Levee.Principal"; t = t.BaseType)
        {
            if (t.GetMembers("Kind").OfType<IPropertySymbol>().FirstOrDefault(p => p.IsOverride) is not { } kind)
            {
                continue;
            }
            if (kind.DeclaringSyntaxReferences.Length != 1 || kind.DeclaringSyntaxReferences[0].GetSyntax() is not PropertyDeclarationSyntax property)
            {
                return false;
            }
            var getter = property.AccessorList?.Accessors.FirstOrDefault(a => a.Keyword.Text == "get");
            var answered = property.ExpressionBody?.Expression ?? getter?.ExpressionBody?.Expression
                ?? (getter?.Body?.Statements is { Count: 1 } statements && statements[0] is ReturnStatementSyntax { Expression: { } returned } ? returned : null);
            if (answered is null || property.AccessorList?.Accessors.Count > 1)
            {
                return false;
            }
            var model = compilation.GetSemanticModel(property.SyntaxTree);
            return model.GetTypeInfo(answered).Type?.ToDisplayString() == "Levee.SubjectKind"
                && model.GetConstantValue(answered) is { HasValue: true, Value: 3 };
        }
        return false;
    }

    private static bool IsAccessSet(ITypeSymbol type) =>
        type is INamedTypeSymbol { Name: "IReadOnlySet", TypeArguments.Length: 1 } set && set.TypeArguments[0].SpecialType == SpecialType.System_String
        && set.ContainingNamespace.ToDisplayString() == "System.Collections.Generic";

    /// <summary>
    /// Why a credential's value on the record (its access words; a delegate's scope key and client too) might not be the one
    /// the token carried: each is the positional parameter's own property, and that property is what Levee reads through its
    /// interface, or the record could hold its caller to anything.
    /// </summary>
    private static string? Held(INamedTypeSymbol type, string[] parameters)
    {
        foreach (var (name, contract, what) in new[]
        {
            ("Access", AccessLimited, "other words"), ("ScopeKey", "Levee.IScopedPrincipal", "another scope"), ("Client", Delegated, "another client"),
            ("Client", StaffDelegated, "another client"), ("Client", ParentDelegated, "another client"),
            ("ParentKey", "Levee.IParentScopedPrincipal", "another parent"), ("ParentKey", ParentDelegated, "another parent"), ("Holder", HeldContract, "another holder"),
        })
        {
            // The database holds a parent's client to the parent its interface answers, so that's the token's, always; a held client's
            // scope is where its holder is, so that's the key's too.
            if (!parameters.Contains(name) || (name is not ("Access" or "ParentKey" or "Holder") && !parameters.Contains("Client") && !parameters.Contains("Holder"))
                // A client is a member's delegate's or a staff delegate's, whichever the record's kind is (LEVEE044 holds it to that).
                || (name is "Client" or "ParentKey" && !type.AllInterfaces.Any(i => i.ToDisplayString() == contract)))
            {
                continue;
            }
            var property = type.GetMembers(name).OfType<IPropertySymbol>().FirstOrDefault();
            var positional = property is { DeclaringSyntaxReferences.Length: 1 } && property.DeclaringSyntaxReferences[0].GetSyntax() is ParameterSyntax { Parent.Parent: RecordDeclarationSyntax };
            var member = type.AllInterfaces.FirstOrDefault(i => i.ToDisplayString() == contract)?.GetMembers(name).FirstOrDefault();
            var implemented = member is not null && SymbolEqualityComparer.Default.Equals(type.FindImplementationForInterfaceMember(member), property);
            if (!(positional && implemented && property!.SetMethod is null or { IsInitOnly: true }))
            {
                return $"its {name} isn't the positional parameter's own property, so it could hold the caller to {what} than its credential carried";
            }
        }
        return null;
    }

    private static bool Derives(INamedTypeSymbol type, string name)
    {
        for (var t = type.BaseType; t is not null; t = t.BaseType)
        {
            if (t.ToDisplayString() == name)
            {
                return true;
            }
        }
        return false;
    }

    private static void Report(SourceProductionContext context, Location location, INamedTypeSymbol type, int kind, string why, string fix) =>
        context.ReportDiagnostic(Diagnostic.Create(Descriptors.SignedInShape, location, type.Name,
            Callers.FirstOrDefault(c => c.Kind == kind).Name ?? kind.ToString(System.Globalization.CultureInfo.InvariantCulture), why, fix));
}
