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
        var name = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(key)));
        var sent = Path.Combine(settings.Directory, $"{name}.eml");
        if (File.Exists(sent))
        {
            return Unit.Value;
        }
        // Written whole beside it first, so a message is there only once it's complete; a code is a credential, so the file
        // is its owner's alone.
        var draft = Path.Combine(settings.Directory, $"{name}.{Guid.NewGuid():N}.tmp");
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
        if (!OperatingSystem.IsWindows())
        {
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        }
        try
        {
            await using (var file = new FileStream(draft, options))
            {
                await file.WriteAsync(Encoding.UTF8.GetBytes(
                    $"Date: {time.GetUtcNow():R}\nTo: {mail.To ?? mail.Tenant}\nSubject: {mail.Subject}\n\n{mail.Body}\n"), ct);
            }
            // Never over another: of two sends with one key, the first published is kept.
            File.Move(draft, sent, overwrite: false);
        }
        catch (IOException) when (File.Exists(sent))
        {
        }
        finally
        {
            File.Delete(draft);
        }
        return Unit.Value;
    }
}
// end-snippet
