using Microsoft.Extensions.DependencyInjection;

namespace Levee.Identity;

/// <summary>
/// The module this Host side serves, composed where the Host composes: staff, and where a supplied scheme's secret is sealed,
/// are the module's, installed by the Tool. A Host whose composition the generator wrote is refused at build
/// (LEVEE198); this holds one composed by hand.
/// </summary>
internal sealed class IdentityComposedAtStart : ILeveeStartCheck
{
    public static IdentityComposedAtStart Instance { get; } = new();

    public Task<IReadOnlyList<string>> ProblemsAsync(IServiceProvider services, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<string>>(services.GetService<ComposedModules>()?.All.Any(m => m.Name == IdentityModuleSchema.Name) == true
            ? []
            : [IdentityComposedChecks.Uncomposed.Format()]);
}

internal static class IdentityComposedChecks
{
    public static readonly StartupCheck Uncomposed = new("Sign-in",
        "The Host serves Levee.Identity's Host side (o.Identity in AddLeveeHost), and the app doesn't compose Levee.Identity, the module it serves, so the platform's staff "
        + "a sign-in is matched to aren't kept, nor a supplied scheme's secret declared. Fix: reference the Levee.Identity package from the project that declares "
        + "the app's context, <PackageReference Include=\"Levee.Identity\" />, and install it with LeveeSchema.Modules(LeveeComposition.Modules) where the "
        + "Tool runs the grants.");
}
