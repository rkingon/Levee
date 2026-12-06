using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace Levee.Identity;

/// <summary>
/// Development's signing and encryption certificates, made once per app and kept in the user's own application data, so a
/// restart of the Host (every <c>dotnet watch</c> edit) doesn't end every sign-in. Never read outside Development.
/// </summary>
internal static class DevelopmentCertificates
{
    private static readonly Lock Making = new();

    public static X509Certificate2 Load(string application, string purpose, X509KeyUsageFlags usage)
    {
        var directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.Create), "Levee", "identity");
        var path = Path.Combine(directory, $"{string.Concat(application.Split(Path.GetInvalidFileNameChars()))}.{purpose}.pfx");
        lock (Making)
        {
            if (File.Exists(path))
            {
                var kept = X509CertificateLoader.LoadPkcs12FromFile(path, password: null, X509KeyStorageFlags.Exportable);
                if (kept.NotAfter > DateTime.Now.AddDays(1))
                {
                    return kept;
                }
            }
            Directory.CreateDirectory(directory);
            using var key = RSA.Create(2048);
            var request = new CertificateRequest($"CN=Levee development {purpose} ({application})", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            request.CertificateExtensions.Add(new X509KeyUsageExtension(usage, critical: true));
            using var made = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddYears(2));
            var pfx = made.Export(X509ContentType.Pkcs12);
            File.WriteAllBytes(path, pfx);
            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            }
            return X509CertificateLoader.LoadPkcs12(pfx, password: null, X509KeyStorageFlags.Exportable);
        }
    }
}
