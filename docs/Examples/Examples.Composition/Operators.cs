using Examples.Application;
using Levee;
using Microsoft.Extensions.DependencyInjection;

namespace Examples.Composition;

public static class OperatorComposition
{
    // begin-snippet: operator-admission-registration
    /// <summary>The operators' admission, Application's own, registered where the app composes, as an app's admissions are.</summary>
    public static IServiceCollection AddOperatorAdmission(this IServiceCollection services) => services.AddScoped<IAdmission, OperatorAdmission>();
    // end-snippet
}
