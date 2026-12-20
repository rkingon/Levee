using System.Net;
using System.Net.Http.Headers;
using Levee.Http;

namespace Levee.Tests;

/// <summary>Actions whose answer is a document, not a record: read as its bytes.</summary>
internal sealed partial class Vendor
{
    /// <summary>Its read takes whatever status Levee hands it as the document: a 422's body included.</summary>
    [ProviderAction("invoice.pdf", Acts.Reads)]
    public Task<Result<byte[]>> InvoicePdfAsync(string expectedMediaType, CancellationToken ct, string? accept = null) =>
        vendor.SendAsync(accept is null ? ProviderRequest.Get("invoices/1/pdf") : ProviderRequest.Get("invoices/1/pdf").WithHeader("Accept", accept),
            reply => reply.Bytes(expectedMediaType), ct);

    [ProviderAction("invoice.issue", Acts.ByKey)]
    public Task<Result<byte[]>> IssueInvoiceAsync(string key, CancellationToken ct) =>
        vendor.SendAsync(ProviderRequest.Post("invoices").WithIdempotencyKey(key), reply => reply.Bytes("application/pdf"), ct);

    [ProviderAction("invoice.streamed", Acts.Reads)]
    public Task<Result<byte[]>> StreamedInvoiceAsync(CancellationToken ct) =>
        vendor.StreamAsync(ProviderRequest.Get("invoices/1/pdf"), reply => reply.Bytes("application/pdf"), ct);

    [ProviderAction("chat.accepting", Acts.Reads)]
    public Task<Result<ProviderStream<Delta>>> AcceptingChatAsync(string accept, CancellationToken ct) =>
        vendor.StreamAsync<Delta>(ProviderRequest.Post("chat").WithHeader("Accept", accept), ct);
}

public sealed partial class ProviderTests
{
    private static readonly byte[] Pdf = [.. "%PDF-1.7\n"u8, 0x00, 0xFF, 0x80];

    private static HttpResponseMessage Document(byte[] body, string? mediaType, HttpStatusCode status = HttpStatusCode.OK)
    {
        var content = new ByteArrayContent(body);
        content.Headers.ContentType = mediaType is null ? null : MediaTypeHeaderValue.Parse(mediaType);
        return new HttpResponseMessage(status) { Content = content };
    }

    [Theory]
    [InlineData("application/pdf")]
    [InlineData("Application/PDF; name=\"invoice.pdf\"")]
    public async Task A_document_is_read_as_the_bytes_the_vendor_sent_under_its_media_type(string sent)
    {
        _transport.Then((_, _) => Task.FromResult(Document(Pdf, sent)));

        var pdf = await Vendor().InvoicePdfAsync("application/pdf", Ct);

        Assert.Equal(Pdf, pdf.Value);
    }

    [Theory]
    [InlineData("text/html")]
    [InlineData("application/octet-stream")]
    [InlineData(null)]
    public async Task A_body_of_another_media_type_or_none_is_unexpected_and_repeating_it_cant_help(string? sent)
    {
        _transport.Then((_, _) => Task.FromResult(Document(Pdf, sent)));

        var pdf = await Vendor().InvoicePdfAsync("application/pdf", Ct);

        Assert.Equal((ErrorKind.Conflict, LeveeErrors.ProviderUnexpectedResponse, false), (pdf.Error!.Kind, pdf.Error.Code, pdf.Error.Transient));
        Assert.Contains(sent is null ? "names no one media type" : $"is {sent}, not application/pdf", pdf.Error.Message, StringComparison.Ordinal);
        Assert.Single(_transport.Sent);
    }

    [Theory]
    [InlineData("application/pdf", "text/html")]
    [InlineData("text/html", "application/pdf")]
    [InlineData("application/pdf; =", null)]
    public async Task A_body_named_two_media_types_or_one_malformed_is_held_to_neither(string first, string? second)
    {
        _transport.Then((_, _) => Task.FromResult(Named(first, second)));

        var pdf = await Vendor().InvoicePdfAsync("application/pdf", Ct);

        Assert.Equal(LeveeErrors.ProviderUnexpectedResponse, pdf.Error!.Code);
    }

    private static HttpResponseMessage Named(string first, string? second)
    {
        var response = Document(Pdf, null);
        response.Content.Headers.TryAddWithoutValidation("Content-Type", first);
        if (second is not null)
        {
            response.Content.Headers.TryAddWithoutValidation("Content-Type", second);
        }
        return response;
    }

    [Fact]
    public async Task A_document_past_the_cap_is_unexpected_never_read_whole()
    {
        _transport.Then((_, _) => Task.FromResult(Document(new byte[2048], "application/pdf")));

        var pdf = await Vendor(o => o.MaxAnswerBytes = 1024).InvoicePdfAsync("application/pdf", Ct);

        Assert.Equal(LeveeErrors.ProviderUnexpectedResponse, pdf.Error!.Code);
        Assert.Contains("over 1024 bytes", pdf.Error.Message, StringComparison.Ordinal);
        Assert.Contains("contract answers this much, raise MaxAnswerBytes where its ProviderOptions are set (to at most 256 MiB)", pdf.Error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_whole_sends_answer_the_action_reads_is_read_as_bytes_whatever_its_status()
    {
        _transport.Then((_, _) => Task.FromResult(Document(Pdf, "application/pdf", HttpStatusCode.UnprocessableEntity)));

        var pdf = await Vendor().InvoicePdfAsync("application/pdf", Ct);

        Assert.Equal(Pdf, pdf.Value);
    }

    [Fact]
    public async Task A_json_export_is_kept_byte_for_byte()
    {
        var export = "{ \"b\":1,\n  \"a\": [2, 3] }"u8.ToArray();
        _transport.Then((_, _) => Task.FromResult(Document(export, "application/json; charset=utf-8")));

        var kept = await Vendor().InvoicePdfAsync("application/json", Ct);

        Assert.Equal(export, kept.Value);
    }

    [Fact]
    public async Task An_action_that_changes_the_vendor_reads_no_bytes_and_is_told_its_fix()
    {
        _transport.Then((_, _) => Task.FromResult(Document(Pdf, "application/pdf")));

        var issued = await Charging(() => Vendor().IssueInvoiceAsync("invoice-1", Ct));

        Assert.Equal((ErrorKind.Conflict, LeveeErrors.ProviderUnexpectedResponse, false), (issued.Error!.Kind, issued.Error.Code, issued.Error.Transient));
        Assert.Equal(ProviderChecks.BytesOfAChange.Format("vendor", "invoice.issue", Acts.ByKey), issued.Error.Message);
    }

    [Theory]
    [InlineData(HttpStatusCode.OK)]
    [InlineData(HttpStatusCode.UnprocessableEntity)]
    public async Task A_streamed_send_never_reads_bytes_whatever_it_was_answered(HttpStatusCode status)
    {
        _transport.Then((_, _) => Task.FromResult(Document(Pdf, "application/pdf", status)));

        var pdf = await Vendor().StreamedInvoiceAsync(Ct);

        Assert.Equal((ErrorKind.Conflict, LeveeErrors.ProviderUnexpectedResponse, false), (pdf.Error!.Kind, pdf.Error.Code, pdf.Error.Transient));
        Assert.Equal(ProviderChecks.BytesOfAStream.Format("vendor", "invoice.streamed"), pdf.Error.Message);
    }

    [Theory]
    [InlineData("pdf")]
    [InlineData("image/*")]
    [InlineData("application/pdf; charset=utf-8")]
    public async Task A_media_type_read_is_one_type_and_subtype(string mediaType)
    {
        _transport.Then((_, _) => Task.FromResult(Document(Pdf, "application/pdf")));

        await Assert.ThrowsAsync<ArgumentException>(() => Vendor().InvoicePdfAsync(mediaType, Ct));
    }

    [Fact]
    public async Task An_actions_own_accept_is_the_one_sent_and_with_none_levees_is()
    {
        var accepted = new List<string>();
        Task<HttpResponseMessage> Answer(HttpRequestMessage request, string mediaType, byte[] body)
        {
            accepted.Add(request.Headers.Accept.ToString());
            return Task.FromResult(Document(body, mediaType));
        }
        var events = "data: {\"text\":\"a\"}\n\n"u8.ToArray();
        _transport.Then((r, _) => Answer(r, "application/pdf", Pdf))
            .Then((r, _) => Answer(r, "application/pdf", Pdf))
            .Then((r, _) => Answer(r, "text/event-stream", events))
            .Then((r, _) => Answer(r, "text/event-stream", events));
        var vendor = Vendor();

        await vendor.InvoicePdfAsync("application/pdf", Ct, accept: "application/pdf");
        await vendor.InvoicePdfAsync("application/pdf", Ct);
        await using (var stream = (await vendor.AcceptingChatAsync("text/event-stream, application/x-ndjson", Ct)).Value)
        {
            await All(stream, Ct);
        }
        await using (var stream = (await vendor.ChatAsync(Ct)).Value)
        {
            await All(stream, Ct);
        }

        Assert.Equal(["application/pdf", "application/json", "text/event-stream, application/x-ndjson", "text/event-stream"], accepted);
    }

    [Fact]
    public async Task A_stand_ins_document_is_read_as_its_bytes()
    {
        var vendor = Developing(more: s => StandIn(s, (action, _) => action == "invoice.pdf" ? StandInAnswer.Body(HttpStatusCode.OK, "application/pdf", Pdf) : null));

        var pdf = await vendor.InvoicePdfAsync("application/pdf", Ct);

        Assert.Equal(Pdf, pdf.Value);
        Assert.Empty(_transport.Sent);
    }

    [Fact]
    public async Task A_document_read_while_recording_is_passed_through_never_kept_or_logged()
    {
        var recordings = Directory.CreateTempSubdirectory("levee-recordings-").FullName;
        try
        {
            _transport.Then((_, _) => Task.FromResult(Document(Pdf, "application/pdf")));
            var vendor = Developing(variables: new Dictionary<string, string> { [DevProviders.Variable] = "vendor=record", [DevProviders.RecordingsVariable] = recordings });

            var pdf = await vendor.InvoicePdfAsync("application/pdf", Ct);

            Assert.Equal(Pdf, pdf.Value);
            Assert.Empty(Directory.GetFiles(recordings, "*", SearchOption.AllDirectories));
            Assert.All(_logs.Written, w => Assert.DoesNotContain("%PDF", w, StringComparison.Ordinal));
        }
        finally
        {
            Directory.Delete(recordings, recursive: true);
        }
    }

    [Fact]
    public async Task A_body_named_two_media_types_while_recording_is_held_to_neither()
    {
        var recordings = Directory.CreateTempSubdirectory("levee-recordings-").FullName;
        try
        {
            _transport.Then((_, _) => Task.FromResult(Named("application/pdf", "text/html")));
            var vendor = Developing(variables: new Dictionary<string, string> { [DevProviders.Variable] = "vendor=record", [DevProviders.RecordingsVariable] = recordings });

            var pdf = await vendor.InvoicePdfAsync("application/pdf", Ct);

            Assert.Equal(LeveeErrors.ProviderUnexpectedResponse, pdf.Error!.Code);
        }
        finally
        {
            Directory.Delete(recordings, recursive: true);
        }
    }
}
