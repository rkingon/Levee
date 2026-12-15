using System.Globalization;
using System.Reflection;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;

namespace Levee.Docs.Tests;

/// <summary>
/// What a package binds of another package's internals, which only that package's <c>InternalsVisibleTo</c> lets it: read
/// from its source as its build compiled it, so a constant the compiler inlines, a generator's partial and a constructor
/// the compiler writes count as a call does.
/// </summary>
internal static class Reach
{
    /// <summary>Beside each module's and Host side's csproj, as its PublicAPI files are.</summary>
    public const string File = "InternalsReached.txt";

    private static readonly SymbolDisplayFormat Format = new(
        globalNamespaceStyle: SymbolDisplayGlobalNamespaceStyle.Omitted,
        typeQualificationStyle: SymbolDisplayTypeQualificationStyle.NameAndContainingTypesAndNamespaces,
        genericsOptions: SymbolDisplayGenericsOptions.IncludeTypeParameters,
        memberOptions: SymbolDisplayMemberOptions.IncludeContainingType | SymbolDisplayMemberOptions.IncludeParameters
            | SymbolDisplayMemberOptions.IncludeExplicitInterface,
        parameterOptions: SymbolDisplayParameterOptions.IncludeType | SymbolDisplayParameterOptions.IncludeParamsRefOut,
        miscellaneousOptions: SymbolDisplayMiscellaneousOptions.UseSpecialTypes);

    /// <summary>
    /// The project's compile, again: the compiler's own arguments and the files its generators made, both recorded by the
    /// build (src/Directory.Build.targets) in the configuration these tests were built in.
    /// </summary>
    public static CSharpCompilation Compile(string project)
    {
        var directory = Repo.Path("src", project);
        var configuration = typeof(Reach).Assembly.GetCustomAttribute<AssemblyConfigurationAttribute>()!.Configuration;
        var record = Path.Combine(directory, "obj", $"compile.{configuration}");
        if (!System.IO.File.Exists(record + ".args") || !System.IO.File.Exists(record + ".generated"))
        {
            throw new InvalidOperationException($"{project} has no record of its compile in {configuration}: build the solution in {configuration} first.");
        }
        var generated = Lines(record + ".generated");
        if (generated.FirstOrDefault(g => !System.IO.File.Exists(Path.GetFullPath(g, directory))) is { } lost)
        {
            throw new InvalidOperationException($"{project}'s compile made {lost}, which is gone: rebuild it (dotnet build src/{project} -c {configuration} --no-incremental).");
        }
        return Compile(directory, Lines(record + ".args"), generated);
    }

    /// <summary>A compile from its arguments and its generated files, each path relative to <paramref name="directory"/>.</summary>
    public static CSharpCompilation Compile(string directory, IEnumerable<string> arguments, IEnumerable<string> generated)
    {
        var parsed = CSharpCommandLineParser.Default.Parse(arguments, directory, sdkDirectory: null);
        var refused = parsed.Errors.Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
        if (refused.Count > 0 || parsed.CompilationName is null)
        {
            throw new InvalidOperationException($"The compile recorded in {directory} isn't one the compiler takes:\n{string.Join('\n', refused)}");
        }
        var trees = parsed.SourceFiles.Select(f => f.Path).Concat(generated.Select(g => Path.GetFullPath(g, directory)))
            .Select(path => CSharpSyntaxTree.ParseText(System.IO.File.ReadAllText(path), parsed.ParseOptions, path));
        var references = parsed.MetadataReferences.Select(r => MetadataReference.CreateFromFile(Path.GetFullPath(r.Reference, directory), r.Properties));
        return Whole(CSharpCompilation.Create(parsed.CompilationName, trees, references, parsed.CompilationOptions));
    }

    /// <summary>A compile with an error binds less than the build did, and would list less: refused, never read.</summary>
    public static CSharpCompilation Whole(CSharpCompilation compilation)
    {
        var errors = compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error && !d.IsWarningAsError).Take(5).ToList();
        return errors.Count == 0
            ? compilation
            : throw new InvalidOperationException($"{compilation.AssemblyName} doesn't compile as its build did, so what it reaches can't be read:\n"
                + string.Join('\n', errors));
    }

    /// <summary>Each friend's internals the compilation binds, by the friend's assembly name, each as its display.</summary>
    public static SortedDictionary<string, SortedSet<string>> Of(Compilation compilation)
    {
        var friends = compilation.SourceModule.ReferencedAssemblySymbols
            .Where(a => a.GivesAccessTo(compilation.Assembly))
            .ToHashSet<IAssemblySymbol>(SymbolEqualityComparer.Default);
        var reached = new SortedDictionary<string, SortedSet<string>>(StringComparer.Ordinal);

        void Add(ISymbol? symbol, ISymbol? within, ITypeSymbol? receiver = null)
        {
            if (Used(symbol) is { ContainingAssembly: { } assembly } used && friends.Contains(assembly) && ThroughFriend(used, within, receiver))
            {
                if (!reached.TryGetValue(assembly.Name, out var names))
                {
                    reached[assembly.Name] = names = new(StringComparer.Ordinal);
                }
                names.Add(Shown(used).ToDisplayString(Format));
            }
        }

        foreach (var tree in compilation.SyntaxTrees)
        {
            var model = compilation.GetSemanticModel(tree);
            foreach (var node in tree.GetRoot().DescendantNodesAndSelf())
            {
                var within = model.GetEnclosingSymbol(node.SpanStart);
                var info = model.GetSymbolInfo(node);
                Add(info.Symbol, within);
                foreach (var candidate in info.CandidateSymbols)
                {
                    Add(candidate, within);
                }
                foreach (var pattern in Patterns(compilation, model, node))
                {
                    Add(pattern, within);
                }
                if (model.GetOperation(node) is { Parent: null } body)
                {
                    foreach (var operation in body.DescendantsAndSelf())
                    {
                        foreach (var (bound, receiver) in Bound(operation))
                        {
                            Add(bound, within, receiver);
                        }
                    }
                }
                if (model.GetDeclaredSymbol(node) is { } declared)
                {
                    foreach (var implemented in Implemented(compilation, declared))
                    {
                        Add(implemented, declared);
                    }
                }
            }
        }
        return reached;
    }

    public static string Render(string project, IReadOnlyDictionary<string, SortedSet<string>> reached)
    {
        var text = new StringBuilder()
            .Append(CultureInfo.InvariantCulture, $"# What {project} binds of the internals its friends let it see, by friend: a change here is a change to its reach.\n")
            .Append(CultureInfo.InvariantCulture, $"# Generated from its source as its build compiled it; {Repo.Rewrite}.\n");
        foreach (var (friend, names) in reached)
        {
            text.Append(CultureInfo.InvariantCulture, $"\n[{friend}]\n");
            foreach (var name in names)
            {
                text.Append(name).Append('\n');
            }
        }
        return text.ToString();
    }

    private static string[] Lines(string path) => [.. System.IO.File.ReadAllLines(path).Where(l => l.Length > 0)];

    /// <summary>
    /// What an operation calls, makes, reads or writes, with the receiver it's reached through, including what no name in the
    /// source spells: an implicit base(), an operator.
    /// </summary>
    private static IEnumerable<(ISymbol? Symbol, ITypeSymbol? Receiver)> Bound(Microsoft.CodeAnalysis.IOperation operation) => operation switch
    {
        IInvocationOperation call => [(call.TargetMethod, Receiver(call.Instance))],
        IObjectCreationOperation made => [(made.Constructor, null)],
        IPropertyReferenceOperation property => Accessors(property).Select(a => (a, Receiver(property.Instance))),
        IMemberReferenceOperation member => [(member.Member, Receiver(member.Instance))],
        IConversionOperation conversion => [(conversion.OperatorMethod, null)],
        IUnaryOperation unary => [(unary.OperatorMethod, null)],
        IBinaryOperation binary => [(binary.OperatorMethod, null)],
        ICompoundAssignmentOperation compound => [(compound.OperatorMethod, null)],
        IIncrementOrDecrementOperation step => [(step.OperatorMethod, null)],
        IListPatternOperation list => [(list.LengthSymbol, null), (Getter(list.IndexerSymbol), null)],
        ISlicePatternOperation slice => [(slice.SliceSymbol is IPropertySymbol range ? Getter(range) : slice.SliceSymbol, null)],
        ICollectionExpressionOperation collection => [(collection.ConstructMethod, null)],
        _ => [],
    };

    /// <summary>What reading a property runs: its getter, whose accessibility may be narrower than the property's.</summary>
    private static ISymbol? Getter(ISymbol? symbol) => symbol is IPropertySymbol property ? property.GetMethod ?? (ISymbol)property : symbol;

    /// <summary>The type an instance member is reached through; none for this or base, which is the user's own.</summary>
    private static ITypeSymbol? Receiver(Microsoft.CodeAnalysis.IOperation? instance) =>
        instance is IInstanceReferenceOperation ? null : instance?.Type;

    /// <summary>
    /// The accessor a use runs: an initializer, an assignment or a deconstruction into it its setter, a read its getter, a
    /// compound assignment both.
    /// </summary>
    private static IEnumerable<ISymbol?> Accessors(IPropertyReferenceOperation property)
    {
        Microsoft.CodeAnalysis.IOperation target = property;
        while (target.Parent is ITupleOperation tuple)
        {
            target = tuple;
        }
        var written = target.Parent switch
        {
            ISimpleAssignmentOperation simple when simple.Target == target => (Get: false, Set: true),
            IDeconstructionAssignmentOperation deconstruction when deconstruction.Target == target => (Get: false, Set: true),
            IAssignmentOperation other when other.Target == target => (Get: true, Set: true),
            IIncrementOrDecrementOperation => (Get: true, Set: true),
            _ => (Get: true, Set: false),
        };
        return [written.Get ? property.Property.GetMethod ?? (ISymbol)property.Property : null, written.Set ? property.Property.SetMethod : null];
    }

    /// <summary>
    /// What a statement binds by the shape of what it's handed: an enumerator, an awaiter, a disposal, a deconstruction, an
    /// initializer's Add.
    /// </summary>
    private static IEnumerable<ISymbol?> Patterns(Compilation compilation, SemanticModel model, SyntaxNode node)
    {
        switch (node)
        {
            case CommonForEachStatementSyntax loop:
                var each = model.GetForEachStatementInfo(loop);
                IEnumerable<ISymbol?> enumerated = [each.GetEnumeratorMethod, each.MoveNextMethod, Getter(each.CurrentProperty), each.DisposeMethod];
                return loop is ForEachVariableStatementSyntax variables ? enumerated.Concat(Deconstructs(model.GetDeconstructionInfo(variables))) : enumerated;
            case AwaitExpressionSyntax wait:
                var awaited = model.GetAwaitExpressionInfo(wait);
                return [awaited.GetAwaiterMethod, Getter(awaited.IsCompletedProperty), awaited.GetResultMethod];
            case UsingStatementSyntax @using:
                var resources = @using.Declaration?.Variables.Select(v => (model.GetDeclaredSymbol(v) as ILocalSymbol)?.Type)
                    ?? [model.GetTypeInfo(@using.Expression!).Type];
                return resources.Select(t => Disposal(compilation, model, node, t, @using.AwaitKeyword != default));
            case LocalDeclarationStatementSyntax { UsingKeyword.RawKind: not 0 } declared:
                return declared.Declaration.Variables.Select(v => Disposal(compilation, model, node, (model.GetDeclaredSymbol(v) as ILocalSymbol)?.Type, declared.AwaitKeyword != default));
            case AssignmentExpressionSyntax { Left: TupleExpressionSyntax or DeclarationExpressionSyntax } assignment:
                return Deconstructs(model.GetDeconstructionInfo(assignment));
            case InitializerExpressionSyntax { RawKind: (int)SyntaxKind.CollectionInitializerExpression } initializer:
                return initializer.Expressions.Select(e => model.GetCollectionInitializerSymbolInfo(e).Symbol);
            default:
                return [];
        }
    }

    private static IEnumerable<ISymbol?> Deconstructs(DeconstructionInfo info) =>
        info.Nested.SelectMany(Deconstructs).Prepend(info.Conversion?.MethodSymbol).Prepend(info.Method);

    /// <summary>
    /// The Dispose or DisposeAsync a using of <paramref name="type"/> runs: an await using's (or a ref struct's) own, one the
    /// user can reach, declared on it or a base; else the interface's, which is public whatever implements it.
    /// </summary>
    private static ISymbol? Disposal(Compilation compilation, SemanticModel model, SyntaxNode node, ITypeSymbol? type, bool async)
    {
        var name = async ? "DisposeAsync" : "Dispose";
        if (async || type?.IsRefLikeType == true)
        {
            var within = model.GetEnclosingSymbol(node.SpanStart) is { } user ? user as INamedTypeSymbol ?? user.ContainingType : null;
            for (var t = type; t is not null; t = t.BaseType)
            {
                var reachable = t.GetMembers(name).OfType<IMethodSymbol>()
                    .Where(m => !m.IsStatic && compilation.IsSymbolAccessibleWithin(m, (ISymbol?)within ?? compilation.Assembly));
                if (OverloadFor(reachable) is { } own)
                {
                    return own;
                }
            }
        }
        var contract = async ? compilation.GetTypeByMetadataName("System.IAsyncDisposable") : compilation.GetSpecialType(SpecialType.System_IDisposable);
        return contract?.GetMembers(name).FirstOrDefault();
    }

    /// <summary>
    /// What a declaration binds by overriding or implementing it, or, for a class whose constructor passes its base nothing
    /// (one the compiler writes, or a primary constructor with no base arguments), the base constructor that's called.
    /// </summary>
    private static IEnumerable<ISymbol?> Implemented(Compilation compilation, ISymbol declared)
    {
        switch (declared)
        {
            case IMethodSymbol method:
                return [method.OverriddenMethod];
            case IPropertySymbol property:
                return [property.OverriddenProperty];
            case IEventSymbol @event:
                return [@event.OverriddenEvent];
            case INamedTypeSymbol type:
                var implemented = type.AllInterfaces.SelectMany(i => i.GetMembers())
                    .Where(m => SymbolEqualityComparer.Default.Equals(type.FindImplementationForInterfaceMember(m)?.ContainingAssembly, compilation.Assembly));
                var passesNothing = type.TypeKind == TypeKind.Class
                    && type.InstanceConstructors.Any(c => (c.IsImplicitlyDeclared && !Copies(c, type)) || PrimaryPassingNothing(c));
                return passesNothing && type.BaseType is { } baseType ? implemented.Append(Parameterless(compilation, baseType, type)) : implemented;
            default:
                return [];
        }
    }

    /// <summary>A record's copy constructor, which calls its base's copy constructor, never base().</summary>
    private static bool Copies(IMethodSymbol constructor, INamedTypeSymbol type) =>
        constructor.Parameters is [{ Type: var copied }] && SymbolEqualityComparer.Default.Equals(copied, type);

    private static bool PrimaryPassingNothing(IMethodSymbol constructor) =>
        constructor.DeclaringSyntaxReferences.Select(r => r.GetSyntax()).OfType<TypeDeclarationSyntax>().ToList() is { Count: > 0 } declarations
        && !declarations.Any(d => d.BaseList?.Types.Any(t => t is PrimaryConstructorBaseTypeSyntax) == true);

    /// <summary>The base constructor <c>base()</c> picks.</summary>
    private static IMethodSymbol? Parameterless(Compilation compilation, INamedTypeSymbol baseType, INamedTypeSymbol within) =>
        OverloadFor(baseType.InstanceConstructors.Where(c => compilation.IsSymbolAccessibleWithin(c, within)));

    /// <summary>
    /// The overload a call with no arguments picks, as overload resolution ranks them: one taking none, then one whose
    /// parameters are all optional, then a params array.
    /// </summary>
    private static IMethodSymbol? OverloadFor(IEnumerable<IMethodSymbol> methods)
    {
        var candidates = methods.ToList();
        return candidates.FirstOrDefault(c => c.Parameters.Length == 0)
            ?? candidates.FirstOrDefault(c => c.Parameters.All(p => p.IsOptional))
            ?? candidates.FirstOrDefault(c => c.Parameters.All(p => p.IsOptional || p.IsParams));
    }

    /// <summary>The declaration a use names: a generic's definition, an extension as declared.</summary>
    private static ISymbol? Used(ISymbol? symbol)
    {
        symbol = symbol switch
        {
            IAliasSymbol alias => alias.Target,
            IMethodSymbol { ReducedFrom: { } extension } => extension,
            _ => symbol,
        };
        return symbol?.OriginalDefinition is { Kind: SymbolKind.NamedType or SymbolKind.Method or SymbolKind.Field or SymbolKind.Property or SymbolKind.Event } bound
            ? bound
            : null;
    }

    /// <summary>An accessor as its property or event, unless it's the accessor alone that's internal.</summary>
    private static ISymbol Shown(ISymbol used) =>
        used is IMethodSymbol { AssociatedSymbol: { } owner } accessor && accessor.DeclaredAccessibility == owner.DeclaredAccessibility ? owner : used;

    /// <summary>
    /// Whether only a friend reaches it from <paramref name="within"/>: it or a type around it is internal, or protected
    /// internal where neither the user derives from the type that declares it nor, for an instance member, is the receiver
    /// the user's own type or one deriving it.
    /// </summary>
    private static bool ThroughFriend(ISymbol symbol, ISymbol? within, ITypeSymbol? receiver)
    {
        for (var s = symbol; s is not null; s = s.ContainingType)
        {
            var friendOnly = s.DeclaredAccessibility switch
            {
                Accessibility.Public or Accessibility.Protected => false,
                Accessibility.ProtectedOrInternal => !AsProtected(within, s.ContainingType, SymbolEqualityComparer.Default.Equals(s, symbol) && !symbol.IsStatic ? receiver : null),
                _ => true,
            };
            if (friendOnly)
            {
                return true;
            }
        }
        return false;
    }

    private static bool AsProtected(ISymbol? within, INamedTypeSymbol? declaring, ITypeSymbol? receiver)
    {
        for (var type = within as INamedTypeSymbol ?? within?.ContainingType; type is not null; type = type.ContainingType)
        {
            if (Derives(type.BaseType, declaring) && (receiver is null || Derives(receiver, type)))
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>Whether <paramref name="type"/> is <paramref name="ancestor"/> or derives from it.</summary>
    private static bool Derives(ITypeSymbol? type, ITypeSymbol? ancestor)
    {
        for (var t = type; t is not null; t = t.BaseType)
        {
            if (SymbolEqualityComparer.Default.Equals(t.OriginalDefinition, ancestor?.OriginalDefinition))
            {
                return true;
            }
        }
        return false;
    }
}
