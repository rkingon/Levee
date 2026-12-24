using System.Net;
using System.Text.Json.Serialization;
using Examples.Application;
using Examples.Domain;
using Levee;
using Levee.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Examples.Adapters;

internal static class DriveModel
{
    public const string DriveTable = "drive_connections";

    // Keyed by the id the app picks, which the grant's tokens are kept under, with the grant's own id beside it.
    public static void MapDrive(this ModelBuilder modelBuilder) =>
        modelBuilder.Entity<DriveConnection>(e =>
        {
            e.ToTable(DriveTable);
            e.HasKey(c => c.Id);
            e.Property(c => c.Id).ValueGeneratedNever();
        });
}

internal sealed class EfDriveConnections(AppDbContext db) : IDriveConnections
{
    public void Add(DriveConnection connection) => db.Set<DriveConnection>().Add(connection);

    public Task<DriveConnection?> FindAsync(Guid id, CancellationToken ct) => db.Set<DriveConnection>().SingleOrDefaultAsync(c => c.Id == id, ct);
}

// begin-snippet: consent-client
// Sent with the token Levee has for the member's consent: the action takes the grant, never a token.
[Provider("acme_drive", Naming = JsonKnownNamingPolicy.SnakeCaseLower, Dev = DevUses.Real, Because = "A user's Drive is reached under their own consent, and Acme's sandbox has no consent screen to grant one")]
internal sealed partial class AcmeDriveApi(ProviderClient<AcmeDriveApi> drive)
{
    [ProviderAction("files.list", Acts.Reads)]
    public Task<Result<AcmeFiles>> FilesAsync(OAuthGrant grant, CancellationToken ct) =>
        drive.SendAsync<AcmeFiles>(ProviderRequest.Get("files").WithCredential(ProviderCredential.Granted(grant)), ct);
}

internal sealed record AcmeFiles(int Count);
// end-snippet

internal sealed partial class AcmeDriveApi
{
    // begin-snippet: provider-upload
    // A mail's attachment saved to the member's Drive, under their consent: its metadata and its bytes, one multipart/related
    // upload. Acme holds a create to no key, so Levee's marker does; the file's id is the send id, so a run that finds an
    // earlier send may have landed reads the file back by it, which Acme documents as complete.
    [ProviderAction("files.upload", Acts.Once)]
    public Task<Result<AcmeFile>> UploadAsync(OAuthGrant grant, string name, string mediaType, byte[] bytes, [SendId] string sendId, CancellationToken ct) =>
        drive.SendAsync<AcmeFile>(ProviderRequest.Post("upload/files?uploadType=multipart",
                ProviderContent.Related(ProviderPart.Json(new AcmeFileMetadata(sendId, name, mediaType)), ProviderPart.Bytes(mediaType, bytes)))
            .WithCredential(ProviderCredential.Granted(grant)).WithIdempotencyKey(sendId), c => FileAsync(grant, sendId, c), ct);

    [ProviderAction("files.get", Acts.Reads)]
    public Task<Result<Landing<AcmeFile>>> FileAsync(OAuthGrant grant, [SendId] string id, CancellationToken ct) =>
        drive.SendAsync<Landing<AcmeFile>>(ProviderRequest.Get($"files/{Uri.EscapeDataString(id)}").WithCredential(ProviderCredential.Granted(grant)), reply => reply.Status switch
        {
            HttpStatusCode.OK => reply.Read<AcmeFile>().Map(file => Landing.Of(file)),
            HttpStatusCode.NotFound => Landing<AcmeFile>.Absent,
            _ => reply.Unexpected(),
        }, ct);
    // end-snippet
}

internal sealed record AcmeFileMetadata(string Id, string Name, string MimeType);

internal sealed record AcmeFile(string Id, string Name);

// begin-snippet: consent-adapter
// The consent begun, finished and let go through Levee, which keeps the grant; the sends carry it.
internal sealed class AcmeDrive(AcmeDriveApi drive, AuthorizationCode<AcmeDriveApi> consents) : IDrive
{
    public Task<Result<OAuthConsentRequest>> BeginConsentAsync(OAuthGrant grant, CancellationToken ct) => consents.BeginAsync(grant, ct);

    public Task<Result<Unit>> FinishConsentAsync(OAuthConsentCallback callback, CancellationToken ct) => consents.FinishAsync(callback, ct);

    public Task DisconnectAsync(OAuthGrant grant, CancellationToken ct) => consents.DisconnectAsync(grant, ct);

    public async Task<Result<int>> CountFilesAsync(OAuthGrant grant, CancellationToken ct) => (await drive.FilesAsync(grant, ct)).Map(f => f.Count);
}
// end-snippet

// begin-snippet: consent-setup
// The vendor's addresses and the app's client there: Levee asks each member's consent, exchanges their code, keeps and refreshes the grant.
[Settings("AcmeDrive")]
internal sealed partial record AcmeDriveSettings(Uri Url, Uri AuthorizeUrl, Uri TokenUrl, string ClientId, [property: Secret] string ClientSecret, Uri RedirectUrl);

internal static class AcmeDriveSetup
{
    [AdapterSetup]
    internal static void AddAcmeDrive(IServiceCollection services, IConfiguration configuration) =>
        services.AddLeveeProvider<AcmeDriveApi, AcmeDriveSettings>(settings => settings.Url)
            .AddLeveeAuthorizationCode<AcmeDriveSettings>(
                settings => new AuthorizationCodeClient(settings.AuthorizeUrl, settings.TokenUrl, settings.ClientId, settings.ClientSecret, settings.RedirectUrl),
                options =>
                {
                    // As Acme spells it, and what Acme needs to issue a refresh token.
                    options.Scope = "files.read offline_access";
                    options.Parameters["access_type"] = "offline";
                });
}
// end-snippet

// begin-snippet: consent-hosts
// Acme's documents are at another host, under the member's one consent to Acme: a provider of its own, its own origin, sending
// the Drive's grant. The Drive's provider owns it: it's consented to, refreshed and disconnected there.
[Settings("AcmeDocs")]
internal sealed partial record AcmeDocsSettings(Uri Url);

[Provider("acme_docs", Naming = JsonKnownNamingPolicy.SnakeCaseLower, Dev = DevUses.Real, Because = "A user's documents are reached under their own consent to Acme Drive")]
internal sealed class AcmeDocsApi(ProviderClient<AcmeDocsApi> docs)
{
    [ProviderAction("documents.list", Acts.Reads)]
    public Task<Result<AcmeFiles>> DocumentsAsync(OAuthGrant grant, CancellationToken ct) =>
        docs.SendAsync<AcmeFiles>(ProviderRequest.Get("documents").WithCredential(ProviderCredential.Granted(grant)), ct);
}

internal static class AcmeDocsSetup
{
    [AdapterSetup]
    internal static void AddAcmeDocs(IServiceCollection services, IConfiguration configuration) =>
        services.AddLeveeProvider<AcmeDocsApi, AcmeDocsSettings>(settings => settings.Url).AddLeveeGrantOf<AcmeDriveApi>();
}
// end-snippet
