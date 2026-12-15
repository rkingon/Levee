namespace Levee.Web;

/// <summary>
/// A web's settings. Its <see cref="Pages"/> are the app's to name; every other has the conventional default, a path a plain
/// one of the web's, which a web sets only to move away from it.
/// </summary>
public sealed class LeveeWebOptions
{
    /// <summary>Where the web answers what Levee.Web maps for it: plain paths of the web's, each the app's to move.</summary>
    public LeveeWebPaths Paths { get; } = new();

    /// <summary>The pages a person reads that Levee.Web answers with, each the app's own component: none has a default.</summary>
    public LeveeWebPages Pages { get; } = new();

    /// <summary>The web's Vite project, relative to its content root.</summary>
    public string Ui { get; set; } = "ui";

    /// <summary>Whether the host runs the web's Vite in Development. Off, it proxies a Vite you run yourself on <see cref="VitePort"/>.</summary>
    public bool RunVite { get; set; } = true;

    /// <summary>The port Vite's dev server listens on, which the host proxies; 0 picks a free one as the host starts.</summary>
    public int VitePort { get; set; }

    /// <summary>How long the host waits for Vite to listen, a first install included, before it refuses to start.</summary>
    public TimeSpan ViteStartTimeout { get; set; } = TimeSpan.FromSeconds(90);

    /// <summary>How often an idle live page's stream sends something, so a proxy doesn't close it.</summary>
    public TimeSpan LiveKeepAlive { get; set; } = TimeSpan.FromSeconds(15);

    /// <summary>How long a browser waits to open a live page's stream again after it ended for a reason that may pass.</summary>
    public TimeSpan LiveRetry { get; set; } = TimeSpan.FromSeconds(2);

    /// <summary>
    /// How long a live page's stream waits after a change for others that come with it (a burst of writes), so the page is
    /// sent one push or one signal for them all.
    /// </summary>
    public TimeSpan LiveCoalesce { get; set; } = TimeSpan.FromMilliseconds(20);

    /// <summary>
    /// How often a live page's stream asks the browser who's signed in there now, as the platform rechecks the stream's own
    /// caller (<c>LeveeOptions.SubscriptionRecheck</c>): signed out, or signed in as someone else, the stream ends and the page
    /// loads again as whoever is. A browser that doesn't answer before the next has its stream ended, to open again as it is.
    /// It asks who, and never replaces the stream's token: the token a push is rendered with is held to
    /// <c>LeveeSignInOptions.Recheck</c>, whatever an answer here says.
    /// </summary>
    public TimeSpan LiveRecheck { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>
    /// Whether a swap (a morph, a boosted navigation) and a navigation between pages animate as a view transition, where the
    /// browser has them and the reader hasn't asked for less motion. Off, every page and swap changes at once.
    /// </summary>
    public bool ViewTransitions { get; set; } = true;

    /// <summary>
    /// How early the browser fetches the page a same-origin link goes to, before it's followed (Speculation Rules). Never a link
    /// marked <c>data-no-prefetch</c> (or inside one), nor one htmx sends or boosts.
    /// </summary>
    public Prefetch Prefetch { get; set; } = Prefetch.Moderate;
}

/// <summary>How early a page's links are fetched before they're followed, as Speculation Rules' eagerness says it.</summary>
public enum Prefetch
{
    /// <summary>Never: a link is fetched as it's followed.</summary>
    None,

    /// <summary>As the link is pressed (a pointer down or a touch).</summary>
    Conservative,

    /// <summary>As the pointer rests on the link, or it's pressed.</summary>
    Moderate,

    /// <summary>As soon as the browser judges the link likely to be followed, before any pointer reaches it.</summary>
    Eager,
}
