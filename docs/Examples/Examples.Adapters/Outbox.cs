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
        // Named by the key, as the vendor holds it: a repeat keeps the message first written. Hashed, so no address is in a
        // file's name and no key is too long for one.
        var sent = Path.Combine(settings.Directory, $"{Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(key)))}.eml");
        if (File.Exists(sent))
        {
            return Unit.Value;
        }
        var writing = Path.Combine(settings.Directory, $"{Guid.NewGuid():N}.tmp");
        await File.WriteAllTextAsync(writing, $"Date: {time.GetUtcNow():R}\nTo: {mail.To ?? mail.Tenant}\nSubject: {mail.Subject}\n\n{mail.Body}\n", ct);
        try
        {
            File.Move(writing, sent, overwrite: false);
        }
        catch (IOException) when (File.Exists(sent))
        {
            File.Delete(writing);
        }
        return Unit.Value;
    }
}
// end-snippet
