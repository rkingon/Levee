using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using Amazon.Runtime;
using Amazon.S3;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.Logging;

namespace Levee.S3.Tests;

public sealed class S3EventDrainTests : IAsyncLifetime
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly FakeS3 _store = new();
    private AmazonS3Client _s3 = null!;

    public async ValueTask InitializeAsync()
    {
        var url = await _store.StartAsync();
        _s3 = new AmazonS3Client(new BasicAWSCredentials("test", "test"), new AmazonS3Config
        {
            ServiceURL = url,
            ForcePathStyle = true,
            AuthenticationRegion = "us-east-1",
            MaxErrorRetry = 0,
        });
    }

    public async ValueTask DisposeAsync()
    {
        _s3.Dispose();
        await _store.DisposeAsync();
    }

    private static ProductEvent Event(string id, string? scope = null, string? holder = null) =>
        new() { EventId = id, Source = "committed", Kind = "operation", Event = "notes.create", At = DateTimeOffset.UnixEpoch, Scope = scope, Holder = holder };

    [Fact]
    public async Task A_batch_is_one_object_keyed_by_its_source_and_id_holding_the_reference_drains_lines()
    {
        var batch = new EventBatch("warehouse", ProductEventSource.Committed, [Event("0197:1", scope: "t1", holder: "agent:1"), Event("0198")]);

        await new S3EventDrain(_s3, "analytics").DeliverAsync(batch, Ct);

        var (key, body) = Assert.Single(_store.Objects);
        Assert.Equal("analytics/events/committed/warehouse.committed.0197-1.jsonl", key);
        var lines = Encoding.UTF8.GetString(body).Split('\n');
        Assert.Equal(["0197:1", "0198", ""], lines.Select(l => l.Length == 0 ? "" : JsonDocument.Parse(l).RootElement.GetProperty("event_id").GetString()));
        Assert.Contains("\"scope\":\"t1\"", lines[0], StringComparison.Ordinal);
        Assert.Contains("\"holder\":\"agent:1\"", lines[0], StringComparison.Ordinal);
        Assert.DoesNotContain("\"scope\"", lines[1], StringComparison.Ordinal);
        Assert.DoesNotContain("\"holder\"", lines[1], StringComparison.Ordinal);
        Assert.Equal(await ReferenceLines(batch), body);
    }

    [Fact]
    public async Task A_retry_overwrites_its_object_with_the_superset()
    {
        var drain = new S3EventDrain(_s3, "analytics", "");

        await drain.DeliverAsync(new EventBatch("warehouse", ProductEventSource.Observed, [Event("a")]), Ct);
        await drain.DeliverAsync(new EventBatch("warehouse", ProductEventSource.Observed, [Event("a"), Event("b")]), Ct);

        var (key, body) = Assert.Single(_store.Objects);
        Assert.Equal("analytics/observed/warehouse.observed.a.jsonl", key);
        Assert.Equal(2, _store.Puts);
        Assert.Equal(2, Encoding.UTF8.GetString(body).TrimEnd('\n').Split('\n').Length);
    }

    [Fact]
    public async Task A_drain_name_a_key_cant_hold_is_escaped_not_a_folder()
    {
        await new S3EventDrain(_s3, "analytics").DeliverAsync(new EventBatch("app/warehouse", ProductEventSource.Committed, [Event("a")]), Ct);

        Assert.Equal("analytics/events/committed/app%2Fwarehouse.committed.a.jsonl", Assert.Single(_store.Objects).Key);
    }

    [Fact]
    public async Task A_failed_put_throws_so_the_batch_is_delivered_again()
    {
        _store.Status = StatusCodes.Status500InternalServerError;

        await Assert.ThrowsAsync<AmazonS3Exception>(() =>
            new S3EventDrain(_s3, "analytics").DeliverAsync(new EventBatch("warehouse", ProductEventSource.Committed, [Event("a")]), Ct));
        Assert.Empty(_store.Objects);
    }

    [Theory]
    [InlineData("events", "events/")]
    [InlineData("/events/", "events/")]
    [InlineData("/", "")]
    public void A_prefix_that_isnt_a_folder_is_refused_with_the_one_it_meant(string prefix, string meant)
    {
        var refused = Assert.Throws<ArgumentException>(() => new S3EventDrain(_s3, "analytics", prefix));

        Assert.Contains($"Fix: new S3EventDrain(<yourS3>, <yourBucket>, \"{meant}\")", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_drain_needs_its_client_and_bucket()
    {
        Assert.Throws<ArgumentNullException>(() => new S3EventDrain(null!, "analytics"));
        Assert.ThrowsAny<ArgumentException>(() => new S3EventDrain(_s3, " "));
    }

    private static async Task<byte[]> ReferenceLines(EventBatch batch)
    {
        var directory = Directory.CreateTempSubdirectory("levee-s3-").FullName;
        try
        {
            await new JsonLinesEventDrain(directory).DeliverAsync(batch, Ct);
            return await File.ReadAllBytesAsync(Assert.Single(Directory.GetFiles(directory)), Ct);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    /// <summary>A bucket over HTTP, path-style, as a real client writes to it: what each PUT's key and body were.</summary>
    internal sealed class FakeS3 : IAsyncDisposable
    {
        private WebApplication? _app;

        public ConcurrentDictionary<string, byte[]> Objects { get; } = new(StringComparer.Ordinal);

        public int Puts => _puts;

        private int _puts;

        public int Status { get; set; } = StatusCodes.Status200OK;

        public async Task<string> StartAsync()
        {
            var builder = WebApplication.CreateSlimBuilder();
            builder.WebHost.UseUrls("http://127.0.0.1:0");
            builder.Logging.ClearProviders();
            _app = builder.Build();
            _app.Run(async context =>
            {
                if (!HttpMethods.IsPut(context.Request.Method))
                {
                    context.Response.StatusCode = StatusCodes.Status405MethodNotAllowed;
                    return;
                }
                Interlocked.Increment(ref _puts);
                using var body = new MemoryStream();
                await context.Request.Body.CopyToAsync(body, context.RequestAborted);
                // Sent whole: an aws-chunked body would be its frames and trailer, not the object.
                if (context.Request.Headers.ContentEncoding.ToString().Contains("aws-chunked", StringComparison.Ordinal))
                {
                    context.Response.StatusCode = StatusCodes.Status400BadRequest;
                    return;
                }
                if (Status != StatusCodes.Status200OK)
                {
                    context.Response.StatusCode = Status;
                    return;
                }
                var target = context.Features.GetRequiredFeature<IHttpRequestFeature>().RawTarget.Split('?')[0];
                Objects[Uri.UnescapeDataString(target.TrimStart('/'))] = body.ToArray();
                context.Response.Headers.ETag = "\"etag\"";
            });
            await _app.StartAsync(Ct);
            return _app.Urls.Single();
        }

        public async ValueTask DisposeAsync()
        {
            if (_app is not null)
            {
                await _app.DisposeAsync();
            }
        }
    }
}
