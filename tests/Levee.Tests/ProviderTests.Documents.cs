using System.Collections.Concurrent;
using System.Net;
using System.Text;
using Levee.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Levee.Tests;

/// <summary>Actions that send a document, not a record: its bytes, or parts beside a record of the vendor's.</summary>
internal sealed partial class Vendor
{
    [ProviderAction("scan.put", Acts.Idempotently)]
    public Task<Result<Unit>> PutScanAsync(string mediaType, byte[] bytes, CancellationToken ct) =>
        vendor.SendAsync<Unit>(ProviderRequest.Put("scans/1", ProviderContent.Bytes(mediaType, bytes)), ct);

    [ProviderAction("scan.put_content", Acts.Idempotently)]
    public Task<Result<Unit>> PutContentAsync(ProviderContent content, CancellationToken ct) =>
        vendor.SendAsync<Unit>(ProviderRequest.Put("scans/1", content), ct);

    [ProviderAction("file.create", Acts.ByKey)]
    public Task<Result<FileMade>> CreateFileAsync(ProviderContent content, string key, CancellationToken ct) =>
        vendor.SendAsync<FileMade>(ProviderRequest.Post("upload/files?uploadType=multipart", content).WithIdempotencyKey(key), ct);

    [ProviderAction("file.billed", Acts.ByKey, Billed = true)]
    public Task<Result<FileMade>> CreateBilledFileAsync(ProviderContent content, string key, CancellationToken ct) =>
        vendor.SendAsync<FileMade>(ProviderRequest.Post("upload/files?uploadType=multipart", content).WithIdempotencyKey(key), ct);

    [ProviderAction("file.keyed_in_body", Acts.ByKey, KeyMember = "request_id")]
    public Task<Result<FileMade>> CreateKeyedInBodyAsync(byte[] bytes, string key, CancellationToken ct) =>
        vendor.SendAsync<FileMade>(ProviderRequest.Post("upload/files", ProviderContent.Bytes("image/png", bytes)).WithIdempotencyKey(key), ct);
}

internal sealed record FileMeta(string Name, string MimeType);

internal sealed record FileMade(string Id);

/// <summary>Metadata a test proves is never written: its member throws as it's read.</summary>
internal sealed record Unwritable(string Name)
{
    public string Stamp => throw new InvalidOperationException("written past the bound");
}

/// <summary>Metadata whose first member alone passes a small bound, its last throwing as it's read.</summary>
internal sealed record UnwritableAfter(string Name, string Note)
{
    public string Stamp => throw new InvalidOperationException("written past the bound");
}

/// <summary>Metadata whose member is computed each time it's read, as a getter a body is written from may be.</summary>
internal sealed record StampedMeta(string Name)
{
    private static int _reads;

    public static int Reads => Volatile.Read(ref _reads);

    public int Stamp => Interlocked.Increment(ref _reads);
}

public sealed partial class ProviderTests
{
    private static readonly byte[] Png = [0x89, .. "PNG\r\n"u8, 0x1A, 0x0A, 0x00, 0xFF];

    private static ProviderContent Upload(byte[]? bytes = null) =>
        ProviderContent.Related(ProviderPart.Json(new FileMeta("scan.png", "image/png")), ProviderPart.Bytes("image/png", bytes ?? Png));

    /// <summary>Each request's body as its bytes, and its Content-Type as sent.</summary>
    private ConcurrentQueue<(byte[] Bytes, string? ContentType)> Bodies(params HttpStatusCode[] answers)
    {
        var bodies = new ConcurrentQueue<(byte[], string?)>();
        foreach (var status in answers)
        {
            _transport.Then(async (request, ct) =>
            {
                bodies.Enqueue((await request.Content!.ReadAsByteArrayAsync(ct), request.Content.Headers.ContentType?.ToString()));
                return new HttpResponseMessage(status) { Content = new StringContent("""{"id":"f-1"}""", Encoding.UTF8, "application/json") };
            });
        }
        return bodies;
    }

    [Theory]
    [InlineData("image/png")]
    [InlineData("text/csv; charset=utf-8")]
    public async Task A_documents_bytes_are_sent_as_they_are_under_their_own_media_type(string mediaType)
    {
        var bodies = Bodies(HttpStatusCode.NoContent);

        var put = await Charging(() => Vendor().PutScanAsync(mediaType, Png, Ct));

        Assert.True(put.IsSuccess, put.Error?.Message);
        var (bytes, contentType) = Assert.Single(bodies);
        Assert.Equal(Png, bytes);
        Assert.Equal(mediaType, contentType);
    }

    [Fact]
    public async Task A_multipart_related_body_sends_its_record_then_its_bytes_each_as_its_part()
    {
        var bodies = Bodies(HttpStatusCode.OK);

        var made = await Charging(() => Vendor().CreateFileAsync(Upload(), "upload-1", Ct));

        Assert.Equal("f-1", made.Value.Id);
        var (bytes, contentType) = Assert.Single(bodies);
        Assert.Matches("""^multipart/related; boundary=levee_[0-9a-f]{48}; type="application/json"$""", contentType);
        var parts = SentPart.Of(contentType, bytes, System.Text.Json.JsonSerializerOptions.Default);
        Assert.Equal(["application/json; charset=UTF-8", "image/png"], parts.Select(p => p.ContentType));
        Assert.Equal("""{"name":"scan.png","mime_type":"image/png"}""", Encoding.UTF8.GetString(parts[0].Bytes.Span));
        Assert.Equal(Png, parts[1].Bytes.ToArray());
    }

    [Fact]
    public async Task A_document_sent_again_after_a_failure_is_the_same_bytes_under_the_same_key()
    {
        var bodies = Bodies(HttpStatusCode.ServiceUnavailable, HttpStatusCode.OK);

        var made = await Charging(() => Vendor().CreateFileAsync(Upload(), "upload-1", Ct));

        Assert.True(made.IsSuccess, made.Error?.Message);
        Assert.Equal(2, bodies.Count);
        Assert.Equal(bodies.First().Bytes, bodies.Last().Bytes);
        Assert.Equal(bodies.First().ContentType, bodies.Last().ContentType);
        Assert.Single(_transport.Sent.Select(s => s.Key).Distinct());
    }

    [Fact]
    public async Task The_same_parts_are_written_as_the_same_bytes_and_other_parts_under_another_boundary()
    {
        var bodies = Bodies(HttpStatusCode.OK, HttpStatusCode.OK, HttpStatusCode.OK);
        var vendor = Vendor();

        await Charging(() => vendor.CreateFileAsync(Upload(), "upload-1", Ct));
        await Charging(() => vendor.CreateFileAsync(Upload(), "upload-2", Ct));
        await Charging(() => vendor.CreateFileAsync(Upload([1, 2, 3]), "upload-3", Ct));

        var sent = bodies.ToArray();
        Assert.Equal(sent[0].Bytes, sent[1].Bytes);
        Assert.NotEqual(sent[0].ContentType, sent[2].ContentType);
    }

    [Fact]
    public async Task One_content_sent_twice_is_written_once_its_records_getters_run_once()
    {
        var bodies = Bodies(HttpStatusCode.OK, HttpStatusCode.OK);
        var vendor = Vendor();
        var content = ProviderContent.Related(ProviderPart.Json(new StampedMeta("scan.png")), ProviderPart.Bytes("image/png", Png));
        var before = StampedMeta.Reads;

        await Charging(() => vendor.CreateFileAsync(content, "upload-1", Ct));
        await Charging(() => vendor.CreateFileAsync(content, "upload-2", Ct));

        Assert.Equal(before + 1, StampedMeta.Reads);
        Assert.Equal(bodies.First().Bytes, bodies.Last().Bytes);
    }

    [Fact]
    public async Task Changing_the_array_after_the_body_is_made_changes_nothing_sent()
    {
        var bodies = Bodies(HttpStatusCode.NoContent);
        var bytes = Png.ToArray();
        var content = ProviderContent.Bytes("image/png", bytes);
        bytes[0] = 0;

        await Charging(() => Vendor().PutContentAsync(content, Ct));

        Assert.Equal(Png, Assert.Single(bodies).Bytes);
    }

    [Fact]
    public async Task A_form_datas_parts_go_by_their_names_and_an_uploads_file_name()
    {
        var bodies = Bodies(HttpStatusCode.OK);
        var form = ProviderContent.FormData(ProviderPart.Json(new FileMeta("scan.png", "image/png")).Named("metadata"),
            ProviderPart.Bytes("image/png", Png).Named("file", "scan.png"));

        await Charging(() => Vendor().CreateFileAsync(form, "upload-1", Ct));

        var (bytes, contentType) = Assert.Single(bodies);
        Assert.StartsWith("multipart/form-data; boundary=levee_", contentType, StringComparison.Ordinal);
        var parts = SentPart.Of(contentType, bytes, System.Text.Json.JsonSerializerOptions.Default);
        Assert.Equal([("metadata", (string?)null), ("file", "scan.png")], parts.Select(p => (p.Name!, p.FileName)));
        Assert.Equal(Png, parts[1].Bytes.ToArray());
    }

    [Fact]
    public async Task A_document_past_the_providers_bound_is_answered_with_its_fix_before_anything_is_recorded_or_sent()
    {
        var ledger = new Ledger(_transport);
        var vendor = Vendor(o => o.MaxRequestBytes = 1024, more: s => s.AddSingleton<IBilledSendLedger>(ledger));

        var made = await Charging(() => vendor.CreateBilledFileAsync(Upload(new byte[1025]), "upload-1", Ct));

        Assert.Equal((ErrorKind.Validation, LeveeErrors.ProviderRequestTooLarge), (made.Error!.Kind, made.Error.Code));
        Assert.Contains("document is more bytes as written than vendor sends in a call (ProviderOptions.MaxRequestBytes, 1024)", made.Error.Message, StringComparison.Ordinal);
        Assert.Contains("Fix: refuse a document this large where the app takes it", made.Error.Message, StringComparison.Ordinal);
        Assert.Empty(_transport.Sent);
        Assert.Empty(ledger.Started);
    }

    [Fact]
    public async Task A_documents_metadata_and_framing_count_toward_the_bound_as_written()
    {
        var made = await Charging(() => Vendor(o => o.MaxRequestBytes = 1024).CreateFileAsync(
            ProviderContent.Related(ProviderPart.Json(new FileMeta(new string('a', 1100), "image/png")), ProviderPart.Bytes("image/png", Png)), "upload-1", Ct));

        Assert.Equal(LeveeErrors.ProviderRequestTooLarge, made.Error!.Code);
        Assert.Empty(_transport.Sent);
    }

    [Fact]
    public async Task A_document_past_the_bound_reads_no_part_after_the_one_that_passed_it()
    {
        var made = await Charging(() => Vendor(o => o.MaxRequestBytes = 1024).CreateFileAsync(
            ProviderContent.Related(ProviderPart.Bytes("image/png", new byte[2048]), ProviderPart.Json(new Unwritable("never read"))), "upload-1", Ct));

        Assert.Equal(LeveeErrors.ProviderRequestTooLarge, made.Error!.Code);
    }

    [Fact]
    public async Task A_record_past_the_bound_is_read_no_further_than_the_member_that_passed_it()
    {
        var made = await Charging(() => Vendor(o => o.MaxRequestBytes = 1024).CreateFileAsync(
            ProviderContent.Related(ProviderPart.Json(new UnwritableAfter(new string('a', 2048), "never read"))), "upload-1", Ct));

        Assert.Equal(LeveeErrors.ProviderRequestTooLarge, made.Error!.Code);
        Assert.Empty(_transport.Sent);
    }

    [Fact]
    public async Task A_key_in_a_documents_member_is_refused_with_where_it_goes_instead()
    {
        var thrown = await Assert.ThrowsAsync<InvalidOperationException>(() => Charging(() => Vendor().CreateKeyedInBodyAsync(Png, "upload-1", Ct)));

        Assert.Equal(ProviderChecks.KeyMemberInDocument.Format("vendor", "file.keyed_in_body", "request_id"), thrown.Message);
        Assert.Empty(_transport.Sent);
    }

    [Fact]
    public async Task A_stand_in_reads_a_documents_parts_as_they_were_sent()
    {
        IReadOnlyList<SentPart>? seen = null;
        var vendor = Developing(more: s => StandIn(s, (action, request) =>
        {
            seen = request.Parts;
            return (StandInAnswer)(StandInAnswer<FileMade>)new FileMade("f-9");
        }));

        var made = await Charging(() => vendor.CreateFileAsync(Upload(), "upload-1", Ct));

        Assert.Equal("f-9", made.Value.Id);
        Assert.Equal(new FileMeta("scan.png", "image/png"), seen![0].Read<FileMeta>());
        Assert.Equal(Png, seen[1].Bytes.ToArray());
        Assert.Empty(_transport.Sent);
    }

    [Theory]
    [InlineData("application/json")]
    [InlineData("application/vnd.api+json")]
    [InlineData("application/x-www-form-urlencoded")]
    [InlineData("multipart/related")]
    [InlineData("image/*")]
    [InlineData("png")]
    public void A_body_that_has_a_shape_of_its_own_or_no_one_media_type_isnt_made_of_bytes(string mediaType) =>
        Assert.Throws<ArgumentException>(() => ProviderContent.Bytes(mediaType, Png));

    [Fact]
    public async Task A_json_document_goes_as_a_part_beside_its_metadata()
    {
        var bodies = Bodies(HttpStatusCode.OK);

        await Charging(() => Vendor().CreateFileAsync(
            ProviderContent.Related(ProviderPart.Json(new FileMeta("export.json", "application/json")), ProviderPart.Bytes("application/json", "{}"u8.ToArray())), "upload-1", Ct));

        var (bytes, contentType) = Assert.Single(bodies);
        Assert.Equal("{}", Encoding.UTF8.GetString(SentPart.Of(contentType, bytes, System.Text.Json.JsonSerializerOptions.Default)[1].Bytes.Span));
    }

    [Fact]
    public void A_related_part_is_known_by_its_place_and_a_form_datas_by_its_name()
    {
        Assert.Throws<ArgumentException>(() => ProviderContent.Related(ProviderPart.Bytes("image/png", Png).Named("file")));
        Assert.Throws<ArgumentException>(() => ProviderContent.FormData(ProviderPart.Bytes("image/png", Png)));
        Assert.Throws<ArgumentException>(() => ProviderPart.Bytes("image/png", Png).Named("fi\"le"));
        Assert.Throws<ArgumentException>(() => ProviderContent.Related());
    }
}
