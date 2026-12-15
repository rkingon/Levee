using Levee.Web;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Levee.AspNetCore;

/// <summary>
/// The pages a person reads that a Host part answers with, each the app's own component, rendered in its own layout: Levee
/// gives it what to say (<see cref="LeveePage{TState}.State"/>). Each is named where the Host composes
/// (<c>services.AddLeveeHostPages(o =&gt; o.ConsentRefused&lt;ConsentRefused&gt;())</c>); a page not named is Levee's plain text.
/// </summary>
public sealed class LeveeHostPages
{
    internal LeveeHostPages()
    {
    }

    internal Type? ConsentRefusedPage { get; private set; }

    /// <summary>
    /// The page a consent's begin or callback that refused the browser answers with, at the refusal's status: why, and the way
    /// back (<see cref="ConsentRefusedState"/>).
    /// </summary>
    public void ConsentRefused<TPage>() where TPage : LeveePage<ConsentRefusedState> => ConsentRefusedPage = typeof(TPage);
}

/// <summary>Names the pages a Host part answers with.</summary>
public static class LeveeHostPagesServiceCollectionExtensions
{
    /// <summary>The pages the Host renders itself, each its own component; one it doesn't name is answered as Levee's plain text.</summary>
    public static IServiceCollection AddLeveeHostPages(this IServiceCollection services, Action<LeveeHostPages> configure)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configure);
        // Named once or again: each call names into the same pages.
        if (services.FirstOrDefault(d => d.ServiceType == typeof(LeveeHostPages))?.ImplementationInstance is not LeveeHostPages pages)
        {
            pages = new LeveeHostPages();
            services.AddSingleton(pages);
            // An app's own page is a component, rendered as an endpoint's result is.
            services.AddRazorComponents();
        }
        configure(pages);
        return services;
    }
}
