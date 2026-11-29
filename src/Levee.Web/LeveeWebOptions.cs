namespace Levee.Web;

/// <summary>A web's settings. Each has the conventional default: a web sets none of them unless it moves away from it.</summary>
public sealed class LeveeWebOptions
{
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
}
