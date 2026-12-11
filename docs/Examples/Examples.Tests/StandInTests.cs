using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Examples.Adapters;
using Levee;
using Levee.Generated;
using Levee.Http;
using Levee.Testing;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Examples.Tests;

/// <summary>
/// A vendor's stand-in on this machine, over https under a development CA, as connections.md#where-its-opened shows it: reached
/// where the CA is named, refused where it isn't. A faked wire replaces the transport, so only a real handshake proves the trust.
/// </summary>
public sealed class StandInTests : IDisposable
{
    private readonly DirectoryInfo _files = Directory.CreateTempSubdirectory("examples-stand-in");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => _files.Delete(recursive: true);

    [Fact]
    public async Task A_stand_in_under_a_development_ca_is_reached_where_its_ca_is_named_and_refused_where_it_isnt()
    {
        using var authority = Authority();
        var ca = Path.Combine(_files.FullName, "ca.pem");
        await File.WriteAllTextAsync(ca, authority.ExportCertificatePem(), Ct);
        await using var standIn = await StandInAsync(authority);
        var url = standIn.Urls.Single();

        var reached = await AreaAsync(url, ca);
        var refused = await AreaAsync(url, null);

        Assert.Equal(new AcmeArea("Springfield", "IL"), reached.Value);
        Assert.False(refused.IsSuccess);
    }

    private static async Task<Result<AcmeArea?>> AreaAsync(string url, string? ca)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Providers:ShippingRates"] = "embedded",
            ["AcmeLookups:Url"] = $"{url}/",
            ["AcmeLookups:DevelopmentCa"] = ca,
        }).Build();
        var services = new ServiceCollection().AddLogging().AddLeveeOperations(configuration);
        services.AddLeveeBilledSendRecorder();
        await using var provider = services.BuildServiceProvider();
        using (AdapterOperation.Enter())
        {
            return await provider.GetRequiredService<AcmeLookupsApi>().AreaAsync("62701", ProviderCredential.Path("conn-1", "key-1"), Ct);
        }
    }

    private static X509Certificate2 Authority()
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=Examples development CA", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign, true));
        return request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddHours(1));
    }

    private static async Task<WebApplication> StandInAsync(X509Certificate2 authority)
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=127.0.0.1", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var names = new SubjectAlternativeNameBuilder();
        names.AddIpAddress(IPAddress.Loopback);
        request.CertificateExtensions.Add(names.Build());
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid("1.3.6.1.5.5.7.3.1")], false));
        // Within the authority's own validity: read from the clock again, its end could fall a second past the authority's.
        using var signed = request.Create(authority, authority.NotBefore, authority.NotAfter, RandomNumberGenerator.GetBytes(8));
        using var withKey = signed.CopyWithPrivateKey(key);
        // Exported and loaded again, so the platform's TLS holds the key as a server's must.
        var served = X509CertificateLoader.LoadPkcs12(withKey.Export(X509ContentType.Pkcs12), null);
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.ConfigureKestrel(kestrel => kestrel.Listen(IPAddress.Loopback, 0, listen => listen.UseHttps(served)));
        var app = builder.Build();
        app.MapGet("/{key}/areas/{zip}", (string key, string zip) => key == "key-1" && zip == "62701"
            ? Results.Json(new { city = "Springfield", state = "IL" })
            : Results.NotFound());
        await app.StartAsync(Ct);
        return app;
    }
}
