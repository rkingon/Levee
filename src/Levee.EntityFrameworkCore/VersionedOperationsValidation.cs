using System.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Levee.EntityFrameworkCore;

internal sealed class VersionedOperations;

/// <summary>
/// What start validates in a scope of its own: disposed asynchronously, as a scoped service that's only async-disposable
/// needs, and without its disposal deciding what was validated.
/// </summary>
internal static class Validated
{
    public static Microsoft.Extensions.Logging.ILogger Log(IServiceProvider provider) =>
        provider.GetService<Microsoft.Extensions.Logging.ILoggerFactory>()?.CreateLogger("Levee.EntityFrameworkCore")
        ?? Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance;

    // Options validation is synchronous: start waits on the disposal here, where nothing else runs.
    public static ValidateOptionsResult In(IServiceScopeFactory scopes, Microsoft.Extensions.Logging.ILogger log, string of,
        Func<IServiceProvider, ValidateOptionsResult> validate)
    {
        var scope = OwnedScope.Of(scopes, log, of);
        try
        {
            return validate(scope.ServiceProvider);
        }
        finally
        {
            scope.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }
    }
}

/// <summary>Every versioned operation in the catalog, and every one held to a root it read, names one root of the app's context.</summary>
internal sealed class VersionedOperationsValidation(Type context, IServiceScopeFactory scopes, Microsoft.Extensions.Logging.ILogger log)
    : IValidateOptions<VersionedOperations>
{
    public ValidateOptionsResult Validate(string? name, VersionedOperations options) => Validated.In(scopes, log, "the versioned operations' check", services =>
    {
        if (services.GetService<OperationCatalog>() is not { } catalog)
        {
            return ValidateOptionsResult.Success;
        }
        // A context unfit to run at all is refused for that, once.
        if ((OneContextValidation.Unconnected(services, context) ?? OneContextValidation.BuiltElsewhere(services, context)) is not null)
        {
            return ValidateOptionsResult.Success;
        }
        var db = (DbContext)services.GetRequiredService(context);
        if (OneContextValidation.Unfit(db) is not null)
        {
            return ValidateOptionsResult.Success;
        }
        var problems = catalog.All.Where(o => typeof(IVersionedOperation).IsAssignableFrom(o.InputType))
            .Select(o => VersionedRoots.Of(db, o.InputType).Problem)
            .Concat(catalog.All.Where(o => ReadVersioned.Is(o.InputType)).Select(o => VersionedRoots.ReadOf(db, o.InputType).Problem))
            .OfType<string>().ToList();
        return problems.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(problems);
    });
}
