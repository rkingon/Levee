using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Configurations;
using Npgsql;
using Testcontainers.PostgreSql;

namespace Levee;

/// <summary>
/// Verified TLS for a test's Postgres, as production has it: a CA of the container's own, and a certificate it signed for
/// the addresses a test reaches the container at, which Postgres serves once its data directory is made. A client trusts the
/// CA by its path (<see cref="RootCertificate"/>), so <c>SSL Mode=VerifyFull</c> holds.
/// </summary>
internal sealed class PostgresTls : IDisposable
{
    private const string Mounted = "/etc/levee-tls";

    private static readonly string[] Local = ["localhost", "127.0.0.1", "::1", "host.docker.internal"];

    private readonly string _directory;

    private PostgresTls(string directory, string rootCertificate, string certificate, string key)
    {
        _directory = directory;
        RootCertificate = rootCertificate;
        Certificate = certificate;
        Key = key;
    }

    /// <summary>The CA's certificate, a PEM file a client names as its Root Certificate.</summary>
    public string RootCertificate { get; }

    /// <summary>The server's certificate and key, PEM.</summary>
    private string Certificate { get; }

    private string Key { get; }

    /// <summary>A CA, and a certificate it signed for the addresses a test reaches a local container at.</summary>
    public static PostgresTls Make()
    {
        var directory = Directory.CreateTempSubdirectory("levee-postgres-tls-").FullName;
        var now = DateTimeOffset.UtcNow;
        using var caKey = RSA.Create(2048);
        var caRequest = new CertificateRequest("CN=Levee test CA", caKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        caRequest.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        caRequest.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign, true));
        caRequest.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(caRequest.PublicKey, false));
        using var ca = caRequest.CreateSelfSigned(now.AddMinutes(-5), now.AddDays(2));

        using var serverKey = RSA.Create(2048);
        var request = new CertificateRequest("CN=localhost", serverKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var names = new SubjectAlternativeNameBuilder();
        foreach (var host in Local)
        {
            if (IPAddress.TryParse(host, out var address))
            {
                names.AddIpAddress(address);
            }
            else
            {
                names.AddDnsName(host);
            }
        }
        request.CertificateExtensions.Add(names.Build());
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, true));
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid("1.3.6.1.5.5.7.3.1")], false));
        request.CertificateExtensions.Add(X509AuthorityKeyIdentifierExtension.CreateFromCertificate(ca, true, false));
        var serial = new byte[16];
        RandomNumberGenerator.Fill(serial);
        serial[0] &= 0x7F;
        using var server = request.Create(ca, now.AddMinutes(-5), now.AddDays(1), serial);

        var root = Path.Combine(directory, "ca.pem");
        File.WriteAllText(root, ca.ExportCertificatePem());
        return new PostgresTls(directory, root, server.ExportCertificatePem(), serverKey.ExportPkcs8PrivateKeyPem());
    }

    /// <summary>
    /// <paramref name="builder"/>'s container serving TLS: the certificate and key copied into the data directory as the
    /// postgres user (who must own a key it reads), and <c>ssl = on</c>, before the server Postgres's image starts last.
    /// </summary>
    public PostgreSqlBuilder Serve(PostgreSqlBuilder builder) => builder
        .WithResourceMapping(Encoding.ASCII.GetBytes(Certificate), FilePath.Of($"{Mounted}/server.crt"))
        .WithResourceMapping(Encoding.ASCII.GetBytes(Key), FilePath.Of($"{Mounted}/server.key"))
        .WithResourceMapping(Encoding.ASCII.GetBytes($"""
            #!/bin/sh
            set -e
            cp {Mounted}/server.crt {Mounted}/server.key "$PGDATA/"
            chmod 600 "$PGDATA/server.key"
            echo "ssl = on" >> "$PGDATA/postgresql.conf"

            """), FilePath.Of("/docker-entrypoint-initdb.d/00-levee-tls.sh"), fileMode: Unix.FileMode755);

    /// <summary><paramref name="connectionString"/>, verified against this CA.</summary>
    public string Verified(string connectionString) =>
        new NpgsqlConnectionStringBuilder(connectionString) { SslMode = SslMode.VerifyFull, RootCertificate = RootCertificate }.ConnectionString;

    public void Dispose()
    {
        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
