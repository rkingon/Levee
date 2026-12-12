using Microsoft.Extensions.DependencyInjection;
using Oxbow;

namespace Levee.Oxbow;

/// <summary>
/// Sealed jobs, as a Host starts: what seals them is registered, and can key a unique job. Oxbow asks for the unique key's
/// secret only as the first unique sealed job is inserted, long after the start, and every process is sealed under
/// <c>sealSecrets</c>, so the first process started with <c>Unique</c> would be the first to find it missing.
/// </summary>
internal sealed class SealedAtStart : ILeveeStartCheck
{
    public static readonly SealedAtStart Instance = new();

    // A probe of the hash, never a job's: it names nothing of the app's.
    private static readonly byte[] Probe = "levee:sealed-at-start"u8.ToArray();

    public Task<IReadOnlyList<string>> ProblemsAsync(IServiceProvider services, CancellationToken ct)
    {
        IJobArgsProtector? protector;
        try
        {
            protector = services.GetService<IJobArgsProtector>();
        }
        catch (Exception e) when (e is InvalidOperationException or ArgumentException)
        {
            return Task.FromResult<IReadOnlyList<string>>([SealChecks.Unmade.Format(e.Message)]);
        }
        if (protector is null)
        {
            return Task.FromResult<IReadOnlyList<string>>([SealChecks.NoProtector.Format()]);
        }
        try
        {
            _ = protector.HashUniqueKey(Probe);
        }
        catch (Exception e) when (e is InvalidOperationException or ArgumentException)
        {
            return Task.FromResult<IReadOnlyList<string>>([SealChecks.NoUniqueKey.Format()]);
        }
        return Task.FromResult<IReadOnlyList<string>>([]);
    }
}

internal static class SealChecks
{
    private const string Area = "Jobs";

    private const string Shape = "services.AddDataProtection() with a key ring every node shares, and AddLeveeJobs(sealSecrets: true).AddArgsEncryption(o => "
        + "o.UniqueKeySecret = Convert.FromBase64String(<yourSettings>.UniqueKeySecret)), the secret at least 32 random bytes, the same on every node, "
        + "a [Secret] of a settings record (openssl rand -base64 32)";

    public static readonly StartupCheck NoProtector = new(Area,
        "Jobs seal their inputs (AddLeveeJobs(sealSecrets: true)), and nothing is registered to seal them, so the first sealed job or process would fail as "
        + "it's enqueued. Fix: " + Shape + ".");

    public static readonly StartupCheck NoUniqueKey = new(Area,
        "Jobs seal their inputs (AddLeveeJobs(sealSecrets: true)), and their sealing has no UniqueKeySecret (ArgsEncryptionOptions): "
        + "a unique job's key is a keyed hash of its sealed input, and every process is sealed, so the first job or process enqueued with "
        + "Unique would fail long after the start. Fix: " + Shape + ".");

    public static readonly StartupCheck Unmade = new(Area,
        "Jobs seal their inputs (AddLeveeJobs(sealSecrets: true)), and what seals them couldn't be made: {0} Fix: " + Shape + ".");
}
