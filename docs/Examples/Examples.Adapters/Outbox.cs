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
        // Named by the key, as the vendor holds it: hashed, so no address is in a name and no key is too long for one.
        var name = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(key)));
        var sent = Path.Combine(settings.Directory, name);
        if (File.Exists(Path.Combine(sent, "message.eml")))
        {
            return Unit.Value;
        }
        // Written whole in a directory of its own, then renamed to the key's: a rename never replaces a directory holding a
        // file, so a message is there only once it's complete, and of two sends with one key, from any process, the first
        // is kept.
        var draft = Directory.CreateDirectory(Path.Combine(settings.Directory, $"{name}.{Guid.NewGuid():N}.tmp")).FullName;
        // A code is a credential, so the file is its owner's alone.
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
        if (!OperatingSystem.IsWindows())
        {
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        }
        try
        {
            await using (var file = new FileStream(Path.Combine(draft, "message.eml"), options))
            {
                await file.WriteAsync(Encoding.UTF8.GetBytes(
                    $"Date: {time.GetUtcNow():R}\nTo: {mail.To ?? mail.Tenant}\nSubject: {mail.Subject}\n\n{mail.Body}\n"), ct);
            }
            Directory.Move(draft, sent);
        }
        catch (IOException) when (File.Exists(Path.Combine(sent, "message.eml")))
        {
        }
        finally
        {
            if (Directory.Exists(draft))
            {
                Directory.Delete(draft, recursive: true);
            }
        }
        return Unit.Value;
    }
}
// end-snippet
