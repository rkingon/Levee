using System.Security.Cryptography;
using System.Text;
using Examples.Application;
using Levee;

namespace Examples.Adapters;

// begin-snippet: mail-outbox
// Development's mail: each message a file in a directory of the developer's, a sign-in code read there. Asked for only where
// Providers:Mail chooses the outbox, so production sets none of it.
[Settings("Outbox", Adapter = typeof(OutboxMailer))]
internal sealed record OutboxSettings(string Directory);

[Adapter("outbox")]
internal sealed class OutboxMailer(OutboxSettings settings, TimeProvider time) : IMailer
{
    public async Task<Result<Unit>> SendAsync(Mail mail, string key, CancellationToken ct)
    {
        Directory.CreateDirectory(settings.Directory);
        // Named by the key, as the vendor holds it: hashed, so no address is in a file's name and no key is too long for one.
        var sent = Path.Combine(settings.Directory, $"{Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(key)))}.eml");
        // Made only if it isn't there, so of two sends with one key the first is kept; a code is a credential, so the file is
        // its owner's alone.
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
        if (!OperatingSystem.IsWindows())
        {
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        }
        FileStream file;
        try
        {
            file = new FileStream(sent, options);
        }
        catch (IOException) when (File.Exists(sent))
        {
            return Unit.Value;
        }
        try
        {
            await using (file)
            {
                await file.WriteAsync(Encoding.UTF8.GetBytes(
                    $"Date: {time.GetUtcNow():R}\nTo: {mail.To ?? mail.Tenant}\nSubject: {mail.Subject}\n\n{mail.Body}\n"), ct);
            }
        }
        catch
        {
            // Unwritten, it's no send: the next with its key writes it whole.
            File.Delete(sent);
            throw;
        }
        return Unit.Value;
    }
}
// end-snippet
