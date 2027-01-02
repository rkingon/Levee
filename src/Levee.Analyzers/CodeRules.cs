using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Levee.Analyzers;

/// <summary>
/// The role-aware code rules. LEVEE003: no wall clock outside tests (TimeProvider.System only where the app composes). LEVEE004:
/// nothing saves, controls a transaction, or sets the scope outside tests and Tools: the dispatcher commits. LEVEE005: services
/// are located only where the app composes. LEVEE018: no connection of its own. LEVEE020: the catalog is the generator's.
/// LEVEE022: no SQL on the change signals' channel.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed partial class CodeRules : DiagnosticAnalyzer
{
    private static readonly ImmutableHashSet<string> TransactionMembers = ImmutableHashSet.Create(
        "SaveChanges", "SaveChangesAsync", "BeginTransaction", "BeginTransactionAsync", "CommitTransaction", "CommitTransactionAsync",
        "RollbackTransaction", "RollbackTransactionAsync", "UseTransaction", "UseTransactionAsync");

    private static readonly ImmutableHashSet<string> TransactionObjectMembers = ImmutableHashSet.Create(
        "Commit", "CommitAsync", "Rollback", "RollbackAsync", "Save", "SaveAsync", "Release", "ReleaseAsync");

    internal static readonly ImmutableHashSet<string> LocatorMembers = ImmutableHashSet.Create(
        "GetService", "GetRequiredService", "GetServices", "GetKeyedService", "GetRequiredKeyedService", "GetKeyedServices", "CreateScope",
        "CreateAsyncScope", "CreateInstance", "GetServiceOrCreateInstance", "CreateFactory");

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics =>
        ImmutableArray.Create(Descriptors.WallClock, Descriptors.WebWallClock, Descriptors.Transaction, Descriptors.ScopeSetting, Descriptors.ServiceLocation, Descriptors.SideConnection, Descriptors.OperationConnection, Descriptors.HandlerClock, Descriptors.HelperClock,
            Descriptors.SeparateContextReach, Descriptors.ByName, Descriptors.Reflected, Descriptors.SignalByHand, Descriptors.ProcessSends, Descriptors.PrincipalMade, Descriptors.PrincipalHeld, Descriptors.ProjectionCaller, Descriptors.HostPartCaller,
            Descriptors.OwnerRun, Descriptors.CatalogByHand, Descriptors.SettingsByHand, Descriptors.StandInByHand, Descriptors.StandInInputByHand, Descriptors.StoredShape, Descriptors.JobQueueReach, Descriptors.OxbowChannel, Descriptors.CancelByHand);

    public override void Initialize(AnalysisContext context)
    {
        // Generated code is held to the rules too: a header is no way out. Levee's own output is skipped by its path.
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.Analyze | GeneratedCodeAnalysisFlags.ReportDiagnostics);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(start =>
        {
            var role = Roles.Of(start.Options);
            if (role == Role.None || !Roles.UsesLevee(start.Compilation))
            {
                return;
            }
            // What a test asserts is published by the generator for the catalog, so a test project is held to writing none by hand.
            start.RegisterSyntaxNodeAction(OnGeneratedAttributeWritten, SyntaxKind.Attribute);
            if (Roles.IsTest(role))
            {
                return;
            }
            start.RegisterOperationAction(c => Known.Unless(c, () => OnProperty(c, role)), OperationKind.PropertyReference);
            start.RegisterOperationAction(c => Known.Unless(c, () => OnInvocation(c, role)), OperationKind.Invocation);
            // A method group is a call deferred: Func<Type, object?> f = services.GetService locates all the same.
            start.RegisterOperationAction(c => Known.Unless(c, () => OnMethodGroup(c, role)), OperationKind.MethodReference);
            start.RegisterOperationAction(c => Known.Unless(c, () => OnCreation(c, role)), OperationKind.ObjectCreation);
            start.RegisterOperationAction(c => Known.Unless(c, () => OnByName(c)), OperationKind.DynamicInvocation);
            start.RegisterSyntaxNodeAction(OnOperationAttributeNamed, SyntaxKind.IdentifierName);
            start.RegisterSymbolAction(OnProcess, SymbolKind.NamedType);
            start.RegisterSymbolAction(c => OnHandlerClock(c, role), SymbolKind.NamedType);
            // A Client's or a Web's principal goes nowhere: it holds no dispatcher, and the platform makes the caller from the
            // credentials it forwards.
            if (role is Role.Kernel or Role.Contracts or Role.Domain or Role.Application or Role.Adapter or Role.Projection or Role.HostPart)
            {
                start.RegisterOperationAction(c => Known.Unless(c, () => OnPrincipalMade(c, role)), OperationKind.ObjectCreation, OperationKind.With);
                start.RegisterSymbolAction(c => OnPrincipalHeld(c, role), SymbolKind.NamedType);
            }
            if (role == Role.HostPart)
            {
                start.RegisterOperationAction(c => Known.Unless(c, () => OnEndpointCaller(c)), OperationKind.AnonymousFunction, OperationKind.MethodReference);
                start.RegisterSymbolAction(OnHandlerCaller, SymbolKind.NamedType);
            }
            start.RegisterSymbolAction(OnSeparateContext, SymbolKind.Method, SymbolKind.Property, SymbolKind.Field);
            // A Tool administers the queue as the owner; everything else reaches it through IJobs.
            if (role != Role.Tool)
            {
                start.RegisterSymbolAction(OnQueueHeld, SymbolKind.Method, SymbolKind.Property, SymbolKind.Field);
                start.RegisterOperationAction(c => Known.Unless(c, () => OnQueueHeldLocally(c)), OperationKind.VariableDeclarator, OperationKind.AnonymousFunction,
                    OperationKind.LocalFunction);
            }
            start.RegisterSymbolAction(OnUnsafeAccessor, SymbolKind.Method);
            start.RegisterOperationAction(c => Known.Unless(c, () => OnSeparateContextHeld(c)), OperationKind.VariableDeclarator, OperationKind.AnonymousFunction,
                OperationKind.LocalFunction);
            if (role != Role.Tool)
            {
                start.RegisterSymbolAction(OnHeld, SymbolKind.Method, SymbolKind.Property);
                start.RegisterOperationAction(c => Known.Unless(c, () => OnLambda(c)), OperationKind.AnonymousFunction);
            }
            // A Tool runs as the owner before the app exists: its transaction and its connections are its own.
            if (role != Role.Tool)
            {
                start.RegisterOperationAction(c => Known.Unless(c, () => OnSqlCall(c)), OperationKind.Invocation, OperationKind.ObjectCreation);
                start.RegisterOperationAction(c => Known.Unless(c, () => OnSqlText(c)), OperationKind.SimpleAssignment);
                start.RegisterOperationAction(c => Known.Unless(c, () => OnScopeSetting(c)), OperationKind.Literal, OperationKind.Binary,
                    OperationKind.InterpolatedString, OperationKind.FieldReference, OperationKind.LocalReference);
            }
        });
    }

    private static void OnProperty(OperationAnalysisContext context, Role role)
    {
        var property = ((IPropertyReferenceOperation)context.Operation).Property;
        var owner = property.ContainingType?.ToDisplayString();
        var clock = (owner, property.Name) switch
        {
            ("System.DateTime", "Now" or "UtcNow" or "Today") => true,
            ("System.DateTimeOffset", "Now" or "UtcNow") => true,
            // NodaTime's TimeProvider.System: registered as the IClock where the app composes, taken through the constructor elsewhere.
            ("NodaTime.SystemClock", "Instance") => !Roles.Composes(role),
            ("Microsoft.VisualBasic.DateAndTime", "Now" or "Today" or "TimeOfDay" or "Timer" or "DateString" or "TimeString") => true,
            ("System.TimeProvider", "System") => !Roles.Composes(role),
            _ => false,
        };
        if (clock)
        {
            context.ReportDiagnostic(Diagnostic.Create(role == Role.Web ? Descriptors.WebWallClock : Descriptors.WallClock, context.Operation.Syntax.GetLocation(), $"{property.ContainingType!.Name}.{property.Name}"));
        }
        else if (ReflectionProperties.Contains(property.Name) && owner is "System.Type" or "System.Reflection.TypeInfo")
        {
            OnReflected(context, role, property.Name, Denoted(((IPropertyReferenceOperation)context.Operation).Instance, 0));
        }
        // Oxbow's accessor is how its inserts join the operation's transaction: Levee registers it for Oxbow, not for the app.
        else if (role != Role.Tool && owner == "Oxbow.IOxbowTransactionAccessor" && property.Name == "Current")
        {
            context.ReportDiagnostic(Diagnostic.Create(Descriptors.OperationConnection, context.Operation.Syntax.GetLocation(), $"{property.ContainingType!.Name}.{property.Name}"));
        }
        // An operation's type, read from its descriptor, is what turns a name into an input to send.
        else if (owner == "Levee.OperationDescriptor" && property.Name is "InputType" or "ResultType")
        {
            context.ReportDiagnostic(Diagnostic.Create(Descriptors.ByName, context.Operation.Syntax.GetLocation(), $"{property.ContainingType!.Name}.{property.Name} is read"));
        }
    }

    private static void OnMethodGroup(OperationAnalysisContext context, Role role)
    {
        var reference = (IMethodReferenceOperation)context.Operation;
        if (role != Role.Tool && IsEndpointHandler(reference))
        {
            foreach (var parameter in reference.Method.Parameters)
            {
                Report(context.ReportDiagnostic, parameter, parameter.Type);
            }
        }
        OnCall(context, role, reference.Method);
    }

    private static bool IsLevee(INamedTypeSymbol? type, string name) =>
        type is not null && type.Name == name && type.ContainingNamespace?.ToDisplayString() == "Levee";

    /// <summary>The registration Levee generates on a provider's stand-in interface (<c>I&lt;YourApi&gt;StandIn.AddStandIn</c>), a way to <c>StandInRegistry.Add</c>.</summary>
    private static bool GeneratedStandInRegistration(IMethodSymbol method) =>
        method is { Name: "AddStandIn", IsStatic: true, ContainingType.TypeKind: TypeKind.Interface }
        && method.ContainingType.GetAttributes().Any(a => a.AttributeClass?.ToDisplayString() == "System.CodeDom.Compiler.GeneratedCodeAttribute"
            && a.ConstructorArguments.FirstOrDefault().Value as string == "Levee");

    private static bool Derives(INamedTypeSymbol? type, string name)
    {
        for (var t = type; t is not null; t = t.BaseType)
        {
            if (t.ToDisplayString() == name)
            {
                return true;
            }
        }
        return false;
    }

    private static readonly ImmutableHashSet<string> DataSourceMembers = ImmutableHashSet.Create(
        "CreateConnection", "OpenConnection", "OpenConnectionAsync", "CreateCommand", "CreateBatch");

    private static void OnInvocation(OperationAnalysisContext context, Role role)
    {
        var invocation = (IInvocationOperation)context.Operation;
        // A step's result, which its job keeps and reads back on every later run.
        var stepped = invocation.TargetMethod switch
        {
            { Name: "StepAsync", TypeArguments.Length: 1 } => invocation.TargetMethod.TypeArguments[0],
            { Name: "LongStepAsync", TypeArguments.Length: 2 } => invocation.TargetMethod.TypeArguments[1],
            _ => null,
        };
        if (stepped is not null && invocation.TargetMethod.ContainingType.ToDisplayString() == "Levee.ProcessContext"
            && Stored(stepped, context.Compilation) is { } step)
        {
            context.ReportDiagnostic(Diagnostic.Create(Descriptors.StoredShape, invocation.Syntax.GetLocation(), $"The step's result {stepped.Name}", step));
        }
        if (ReflectionMembers.Contains(invocation.TargetMethod.Name) && OnReflected(context, role, invocation.TargetMethod.Name, Reflected(invocation)))
        {
            return;
        }
        OnCall(context, role, invocation.TargetMethod);
    }

    private static void OnCall(OperationAnalysisContext context, Role role, IMethodSymbol method)
    {
        // What clients see, and what's pure, sends nothing: a contract that dispatches itself is a surface of its own.
        if (role is Role.Kernel or Role.Contracts or Role.Domain && IsLevee(method.ContainingType, "Dispatcher"))
        {
            context.ReportDiagnostic(Diagnostic.Create(Descriptors.ByName, context.Operation.Syntax.GetLocation(), $"{role} calls Dispatcher.{method.Name}"));
            return;
        }
        // Public only because the root's generated composition, in another assembly, calls it.
        var generatedRegistration = (method.ContainingType.Name.StartsWith("LeveeRegistration_", StringComparison.Ordinal)
                || method.ContainingType.Name.StartsWith("LeveeModule_", StringComparison.Ordinal))
            && method.ContainingType.ContainingNamespace?.ToDisplayString() == "Levee.Generated";
        if ((IsLevee(method.ContainingType, "OperationDescriptor") && method.Name is "Create" or "CreateJoining" or "CreateSubscription" or "HoldingResult" or "ReachingEveryHolder" or "ConsentingForHolder" or "OfModule" or "DestructiveCall" or "EndingPartition")
            || (IsLevee(method.ContainingType, "LeveeServiceCollectionExtensions") && method.Name is "AddLeveePart" or "AddLeveeComposition")
            || generatedRegistration
            || (IsLevee(method.ContainingType, "LeveeStaffCredential") && method.Name is "Validated")
            || (IsLevee(method.ContainingType, "PortSelection") && method.Name is "Select" or "Wants" or "Chooses" or "Offers" or "Offer" or "Bind")
            || (IsLevee(method.ContainingType, "LeveeMeters") && method.Name is "Declare"))
        {
            context.ReportDiagnostic(Diagnostic.Create(Descriptors.CatalogByHand, context.Operation.Syntax.GetLocation(), $"{method.ContainingType.Name}.{method.Name}"));
            return;
        }
        if (IsLevee(method.ContainingType, "SettingsBinding"))
        {
            context.ReportDiagnostic(Diagnostic.Create(Descriptors.SettingsByHand, context.Operation.Syntax.GetLocation(), $"{method.ContainingType.Name}.{method.Name}"));
            return;
        }
        if (method.ContainingType.ToDisplayString() == "Levee.Http.StandInRegistry" && method.Name == "WatchInput")
        {
            context.ReportDiagnostic(Diagnostic.Create(Descriptors.StandInInputByHand, context.Operation.Syntax.GetLocation(), $"{method.ContainingType.Name}.{method.Name}"));
            return;
        }
        if (method.ContainingType.ToDisplayString() == "Levee.Http.StandInRegistry" || GeneratedStandInRegistration(method))
        {
            context.ReportDiagnostic(Diagnostic.Create(Descriptors.StandInByHand, context.Operation.Syntax.GetLocation(), $"{method.ContainingType.Name}.{method.Name}"));
            return;
        }
        // The ways around the run-time guard and the scope, for a Tool's owner work.
        if (role != Role.Tool && method.ContainingType.ToDisplayString() is "Levee.EntityFrameworkCore.LeveeOwner" or "Levee.Identity.LeveeIdentitySetup")
        {
            context.ReportDiagnostic(Diagnostic.Create(Descriptors.OwnerRun, context.Operation.Syntax.GetLocation(), $"{method.ContainingType.Name}.{method.Name}"));
            return;
        }
        // Resolving it is holding it, wherever the app composes too.
        if (LocatorMembers.Contains(method.Name) && IsLocator(method)
            && (method.TypeArguments.Select(Separate).FirstOrDefault(c => c is not null)
                ?? (context.Operation as IInvocationOperation)?.Arguments.Select(a => (a.Value as ITypeOfOperation)?.TypeOperand).Select(Separate).FirstOrDefault(c => c is not null)) is { } resolved)
        {
            context.ReportDiagnostic(Diagnostic.Create(Descriptors.SeparateContextReach, context.Operation.Syntax.GetLocation(), $"{method.Name}<{resolved.Name}>", resolved.Name));
            return;
        }
        if (role != Role.Tool && LocatorMembers.Contains(method.Name) && IsLocator(method)
            && (method.TypeArguments.Select(Queue).FirstOrDefault(c => c is not null)
                ?? (context.Operation as IInvocationOperation)?.Arguments.Select(a => (a.Value as ITypeOfOperation)?.TypeOperand).Select(Queue).FirstOrDefault(c => c is not null)) is { } queue)
        {
            context.ReportDiagnostic(Diagnostic.Create(Descriptors.JobQueueReach, context.Operation.Syntax.GetLocation(), $"{method.Name}<{queue.Name}>", queue.Name));
            return;
        }
        var made = method.TypeArguments.FirstOrDefault() as INamedTypeSymbol;
        if (role != Role.Tool && ((DataSourceMembers.Contains(method.Name) && Derives(method.ContainingType, "System.Data.Common.DbDataSource"))
            || (method.Name == "CreateConnection" && Derives(method.ContainingType, "System.Data.Common.DbProviderFactory"))
            || (method.Name is "Clone" or "CloneWith" && Derives(method.ContainingType, "System.Data.Common.DbConnection"))
            || (method.Name == "GetDbConnection" && method.ContainingType.ToDisplayString() == "Microsoft.EntityFrameworkCore.RelationalDatabaseFacadeExtensions")
            || (method.Name is "GetService" or "GetInfrastructure" && method.ContainingType.ToDisplayString() == "Microsoft.EntityFrameworkCore.Infrastructure.AccessorExtensions")
            || (method.Name == "CreateInstance" && method.ContainingType.ToDisplayString() == "System.Activator"
                && (Derives(made, "System.Data.Common.DbConnection") || Derives(made, "Microsoft.EntityFrameworkCore.DbContext")))
            // EF's design-time factory is dotnet ef's to call, by reflection: called from code, it's a context with no guard.
            || (method.Name is "CreateDbContext" or "CreateDbContextAsync"
                && method.ContainingType.AllInterfaces.Prepend(method.ContainingType).Any(i => $"{i.ContainingNamespace}.{i.MetadataName}"
                    is "Microsoft.EntityFrameworkCore.IDbContextFactory`1" or "Microsoft.EntityFrameworkCore.Design.IDesignTimeDbContextFactory`1"))))
        {
            context.ReportDiagnostic(Diagnostic.Create(Descriptors.SideConnection, context.Operation.Syntax.GetLocation(), $"{method.ContainingType.Name}.{method.Name}"));
            return;
        }
        // CreateVersion7() with no time of its own reads the wall clock.
        if (method.Name == "CreateVersion7" && method.Parameters.Length == 0 && method.ContainingType.ToDisplayString() == "System.Guid")
        {
            context.ReportDiagnostic(Diagnostic.Create(role == Role.Web ? Descriptors.WebWallClock : Descriptors.WallClock, context.Operation.Syntax.GetLocation(), "Guid.CreateVersion7()"));
            return;
        }
        if (role != Role.Tool && ((TransactionMembers.Contains(method.Name) && IsPersistence(method.ContainingType))
            || (TransactionObjectMembers.Contains(method.Name) && IsTransaction(method.ContainingType))))
        {
            context.ReportDiagnostic(Diagnostic.Create(Descriptors.Transaction, context.Operation.Syntax.GetLocation(), $"{method.ContainingType.Name}.{method.Name}"));
        }
        else if (role != Role.Tool && LocatorMembers.Contains(method.Name) && IsLocator(method)
            && (method.TypeArguments.Select(Connection).FirstOrDefault(c => c is not null)
                ?? (context.Operation as IInvocationOperation)?.Arguments.Select(a => (a.Value as ITypeOfOperation)?.TypeOperand).Select(Connection).FirstOrDefault(c => c is not null)) is { } located
            // Composition and a Host resolve the data source to configure the context with; a connection is the side door.
            && (!Roles.Composes(role) || Derives(located, "System.Data.Common.DbConnection")))
        {
            context.ReportDiagnostic(Diagnostic.Create(Descriptors.SideConnection, context.Operation.Syntax.GetLocation(), $"{method.Name}<{located.Name}>"));
        }
        else if (!Roles.Composes(role) && LocatorMembers.Contains(method.Name) && IsLocator(method))
        {
            context.ReportDiagnostic(Diagnostic.Create(Descriptors.ServiceLocation, context.Operation.Syntax.GetLocation(), method.Name));
        }
    }

    private static bool IsPersistence(INamedTypeSymbol? type)
    {
        for (var t = type; t is not null; t = t.BaseType)
        {
            var name = t.ToDisplayString();
            if (name is "Microsoft.EntityFrameworkCore.DbContext" or "Microsoft.EntityFrameworkCore.Infrastructure.DatabaseFacade"
                or "System.Data.Common.DbConnection")
            {
                return true;
            }
        }
        return false;
    }

    private static bool IsTransaction(INamedTypeSymbol? type)
    {
        if (type is null)
        {
            return false;
        }
        static bool Named(INamedTypeSymbol t) => t.ToDisplayString() is "Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction"
            or "System.Data.Common.DbTransaction" or "System.Data.IDbTransaction";
        for (var t = type; t is not null; t = t.BaseType)
        {
            if (Named(t))
            {
                return true;
            }
        }
        return type.AllInterfaces.Any(Named);
    }

    private static bool IsLocator(IMethodSymbol method)
    {
        var owner = method.ContainingType.ToDisplayString();
        // EF's accessor reaches the context's internal services (its connection among them).
        if (owner is "System.IServiceProvider" or "Microsoft.Extensions.DependencyInjection.IServiceScopeFactory"
            or "Microsoft.Extensions.DependencyInjection.IKeyedServiceProvider" or "Microsoft.Extensions.DependencyInjection.ActivatorUtilities"
            or "Microsoft.EntityFrameworkCore.Infrastructure.AccessorExtensions")
        {
            return true;
        }
        var receiver = method.IsExtensionMethod ? (method.ReducedFrom ?? method).Parameters.FirstOrDefault()?.Type.ToDisplayString() : null;
        return receiver is "System.IServiceProvider" or "Microsoft.Extensions.DependencyInjection.IServiceScopeFactory"
            or "Microsoft.Extensions.DependencyInjection.IKeyedServiceProvider";
    }
}
