using System.Net;
using Amazon.S3;
using Amazon.S3.Model;

namespace Levee.S3;

/// <summary>
/// Levee's drain for object storage: each batch one JSON Lines object at <c>{prefix}{source}/{EventBatch.Id}.jsonl</c>
/// (<c>committed</c> or <c>observed</c>), its lines as <see cref="JsonLinesEventDrain"/> writes them. Keyed by the batch, so
/// a retry overwrites the object with the same events or more rather than adding another; a PUT that fails throws, so the
/// batch is delivered again. A store that speaks S3's API (R2, MinIO) is reached through the client's own <c>ServiceURL</c>
/// and <c>ForcePathStyle</c>.
/// </summary>
public sealed class S3EventDrain : IEventDrain
{
    private readonly IAmazonS3 _s3;
    private readonly string _bucket;
    private readonly string _prefix;

    /// <param name="prefix">The folder every object goes under: empty, or ending in <c>/</c>.</param>
    public S3EventDrain(IAmazonS3 s3, string bucket, string prefix = "events/")
    {
        ArgumentNullException.ThrowIfNull(s3);
        ArgumentException.ThrowIfNullOrWhiteSpace(bucket);
        ArgumentNullException.ThrowIfNull(prefix);
        if (prefix.Length > 0 && (!prefix.EndsWith('/') || prefix.StartsWith('/')))
        {
            var folder = prefix.Trim('/');
            throw new ArgumentException(S3Checks.PrefixNotAFolder.Format(prefix, folder.Length == 0 ? "" : folder + "/"), nameof(prefix));
        }
        _s3 = s3;
        _bucket = bucket;
        _prefix = prefix;
    }

    public async Task DeliverAsync(EventBatch batch, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(batch);
        // The id holds the drain's name, which may hold what a key can't: a '/' would be a folder of its own.
        var key = $"{_prefix}{(batch.Source == ProductEventSource.Committed ? "committed" : "observed")}/{Uri.EscapeDataString(batch.Id)}.jsonl";
        using var body = new MemoryStream(JsonLinesEventDrain.Lines(batch), writable: false);
        var answered = await _s3.PutObjectAsync(new PutObjectRequest
        {
            BucketName = _bucket,
            Key = key,
            InputStream = body,
            ContentType = "application/x-ndjson",
            // Whole in memory, so sent as it is with its checksum in a header: a store that can't read aws-chunked takes it too.
            UseChunkEncoding = false,
        }, ct);
        if (answered.HttpStatusCode is < HttpStatusCode.OK or >= HttpStatusCode.MultipleChoices)
        {
            throw new HttpRequestException($"S3 answered {(int)answered.HttpStatusCode} to the batch {batch.Id}'s PUT to {_bucket}/{key}.", null, answered.HttpStatusCode);
        }
    }
}

internal static class S3Checks
{
    public static readonly RunTimeCheck PrefixNotAFolder = new("Product events",
        "An S3EventDrain's prefix is the folder its objects are keyed under, so it ends in '/' and doesn't start with one (or is empty, the "
        + "bucket's root), and \"{0}\" doesn't. Fix: new S3EventDrain(<yourS3>, <yourBucket>, \"{1}\").");
}
