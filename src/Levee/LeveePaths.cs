namespace Levee;

/// <summary>
/// Where a Host maps what Levee serves over HTTP, each a path of its own under the Host's mount (its request's path base, a
/// proxy's <c>X-Forwarded-Prefix</c>), read by the call that maps it.
/// </summary>
public sealed class LeveePaths
{
    internal LeveePaths()
    {
    }

    /// <summary>
    /// The operations (<c>MapLeveeOperations</c>): the catalog at the path, each operation beneath it. A client's
    /// <c>LeveeClientOptions.Prefix</c> names the same.
    /// </summary>
    public string Operations { get; set; } = "/ops";

    /// <summary>Whether the process answers (<c>MapLeveeHealth</c>): an orchestrator's liveness probe.</summary>
    public string Live { get; set; } = "/health/live";

    /// <summary>Whether the Host is ready for traffic (<c>MapLeveeHealth</c>): an orchestrator's readiness probe, a load balancer's check.</summary>
    public string Ready { get; set; } = "/health/ready";
}
