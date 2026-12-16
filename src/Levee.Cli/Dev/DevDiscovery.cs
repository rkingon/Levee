using System.Net.Http.Headers;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;

namespace Levee.Cli;

/// <summary>Where this checkout's collector listens, its token, and the <c>dotnet levee dev</c> that runs it.</summary>
internal sealed record DevCollectorFile(string Url, string Browser, string Token, DevProcess Owner);

/// <summary>
/// How the CLI, and a second <c>dotnet levee dev</c> of the checkout, find its collector: a file in the checkout's
/// <c>.levee</c>, readable by its user alone, since it holds the token. Choosing who runs the collector, replacing a stale
/// file and removing it are each done holding the checkout's lock, so two launches never both start one, and one stopping
/// never removes its successor's.
/// </summary>
internal static class DevDiscovery
{
    internal static string File(string root) => Path.Combine(root, ".levee", "dev-collector.json");

    private static string LockFile(string root) => Path.Combine(root, ".levee", "dev-collector.lock");

    /// <summary>The checkout's lock, waited for a few seconds: another launch choosing or leaving holds it that long at most.</summary>
    public static async Task<IDisposable> LockAsync(string root, CancellationToken ct)
    {
        Directory.CreateDirectory(Path.Combine(root, ".levee"));
        for (var tries = 0; ; tries++)
        {
            try
            {
                return new FileStream(LockFile(root), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose);
            }
            catch (IOException) when (tries < 50)
            {
                await Task.Delay(100, ct);
            }
            catch (IOException)
            {
                throw new CliException($"Another dotnet levee dev of this checkout holds {LockFile(root)} and hasn't let it go. Fix: wait for it to start or stop, then run this again.");
            }
        }
    }

    public static DevCollectorFile? Read(string root)
    {
        try
        {
            return System.IO.File.Exists(File(root)) ? JsonSerializer.Deserialize<DevCollectorFile>(System.IO.File.ReadAllText(File(root)), DevJson.Served) : null;
        }
        catch (Exception e) when (e is JsonException or IOException)
        {
            return null;
        }
    }

    /// <summary>Written whole or not at all: to a file only its user reads, then moved over the last.</summary>
    public static void Publish(string root, DevCollectorFile file)
    {
        var directory = Path.Combine(root, ".levee");
        Directory.CreateDirectory(directory);
        System.IO.File.WriteAllText(Path.Combine(directory, ".gitignore"), "# dotnet levee dev's own: never committed.\n*\n");
        var temporary = Path.Combine(directory, $"dev-collector.{Environment.ProcessId}.tmp");
        using (var stream = Private(temporary))
        using (var writer = new StreamWriter(stream))
        {
            writer.Write(JsonSerializer.Serialize(file, DevJson.Served));
        }
        System.IO.File.Move(temporary, File(root), overwrite: true);
    }

    private static FileStream Private(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            return PrivateOnWindows(path);
        }
        return new FileStream(path, new FileStreamOptions
        {
            Mode = FileMode.Create,
            Access = FileAccess.Write,
            UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite,
        });
    }

    // The checkout's own ACL may let others read it (a shared machine's): this file's is its user's alone.
    [SupportedOSPlatform("windows")]
    private static FileStream PrivateOnWindows(string path)
    {
        var security = new FileSecurity();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        security.AddAccessRule(new FileSystemAccessRule(WindowsIdentity.GetCurrent().User!, FileSystemRights.FullControl, AccessControlType.Allow));
        return new FileInfo(path).Create(FileMode.Create, FileSystemRights.Write | FileSystemRights.ReadData, FileShare.None, 4096, FileOptions.None, security);
    }

    /// <summary>Removes the file if it's still the one this collector wrote: a launch after it may have replaced it.</summary>
    public static async Task RemoveAsync(string root, string token, CancellationToken ct)
    {
        using var held = await LockAsync(root, ct);
        if (Read(root) is { } file && file.Token == token)
        {
            System.IO.File.Delete(File(root));
        }
    }

    /// <summary>
    /// The checkout's collector, if one runs: its file names a process still running (by its id and start time) whose
    /// collector answers. A file whose process has ended is stale, and null. One whose process runs but whose collector
    /// doesn't answer is refused, never replaced: that dev is still the checkout's.
    /// </summary>
    public static async Task<DevCollectorFile?> LiveAsync(string root, CancellationToken ct)
    {
        if (Read(root) is not { } file || !file.Owner.Alive())
        {
            return null;
        }
        if (await AnswersAsync(file, ct))
        {
            return file;
        }
        throw new CliException($"dotnet levee dev runs in this checkout (pid {file.Owner.Pid}), and its collector at {file.Url} doesn't answer. "
            + "Fix: stop that dotnet levee dev (Ctrl+C in its terminal), then run this again.");
    }

    private static async Task<bool> AnswersAsync(DevCollectorFile file, CancellationToken ct)
    {
        try
        {
            using var http = DevClient.Http(file, TimeSpan.FromSeconds(2));
            using var response = await http.GetAsync("health", ct);
            return response.IsSuccessStatusCode;
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            return false;
        }
    }
}

/// <summary>The CLI's way to the checkout's collector: <c>dotnet levee dev trace</c>, <c>inbox</c>, <c>ui</c> and the rest read it.</summary>
internal sealed class DevClient(HttpClient http) : IDisposable
{
    internal const string NotRunning = "No dotnet levee dev is running for this checkout, so there's nothing to read. "
        + "Fix: run dotnet levee dev in another terminal, then this again.";

    /// <param name="wait">How long an answer is waited for: past what the collector itself waits on, where it waits on a Host.</param>
    public static DevClient Open(string workingDirectory, TimeSpan? wait = null)
    {
        var root = DevDatabase.Root(workingDirectory);
        if (DevDiscovery.Read(root) is not { } file || !file.Owner.Alive())
        {
            throw new CliException(NotRunning);
        }
        return new DevClient(Http(file, wait ?? TimeSpan.FromSeconds(10)));
    }

    /// <summary>
    /// A client of the collector named, checked as a Host's sink checks it before it carries the token anywhere: http on a
    /// loopback address. Never through a proxy, never after a redirect.
    /// </summary>
    internal static HttpClient Http(DevCollectorFile file, TimeSpan timeout)
    {
        if (!DevShapes.Loopback(file.Url))
        {
            throw new CliException($"The checkout's collector file names {file.Url}, which isn't http on a loopback address. "
                + $"Fix: delete {DevDiscovery.File("<your-checkout>")} and run dotnet levee dev again.");
        }
        var http = new HttpClient(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false, ConnectTimeout = TimeSpan.FromSeconds(1) })
        {
            BaseAddress = new Uri(file.Url),
            Timeout = timeout,
        };
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", file.Token);
        return http;
    }

    /// <summary>A route's JSON, as the collector serves it; its refusal's message, said as the CLI says one.</summary>
    public async Task<string> GetAsync(string path, CancellationToken ct) => await SendAsync(new HttpRequestMessage(HttpMethod.Get, path.TrimStart('/')), ct);

    /// <param name="lost">What's said where the collector took the request and its answer never came, so what it did may have been done; null where that's as good as never sent.</param>
    public async Task<string> PostAsync(string path, object? body, CancellationToken ct, string? lost = null) =>
        await SendAsync(new HttpRequestMessage(HttpMethod.Post, path.TrimStart('/')) { Content = JsonContent(body) }, ct, lost);

    public async Task<string> DeleteAsync(string path, CancellationToken ct) => await SendAsync(new HttpRequestMessage(HttpMethod.Delete, path.TrimStart('/')), ct);

    /// <summary>What the CLI sends the collector: as a Host does, every member written, since the collector requires each.</summary>
    internal static ByteArrayContent? JsonContent(object? body)
    {
        if (body is null)
        {
            return null;
        }
        var content = new ByteArrayContent(JsonSerializer.SerializeToUtf8Bytes(body, body.GetType(), DevJson.Wire));
        content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        return content;
    }

    private async Task<string> SendAsync(HttpRequestMessage request, CancellationToken ct, string? lost = null)
    {
        using (request)
        {
            HttpResponseMessage response;
            try
            {
                response = await http.SendAsync(request, ct);
            }
            catch (Exception e) when (e is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
            {
                // Not connected, nothing was sent; connected, the collector may have acted on it before its answer was lost.
                throw new CliException(e is HttpRequestException { HttpRequestError: HttpRequestError.ConnectionError } || lost is null ? NotRunning : lost);
            }
            using (response)
            {
                var body = await response.Content.ReadAsStringAsync(ct);
                if (response.IsSuccessStatusCode)
                {
                    return body;
                }
                throw new CliException(Message(body) ?? $"The collector answered {(int)response.StatusCode} to {request.Method} /{request.RequestUri}.");
            }
        }
    }

    private static string? Message(string body)
    {
        try
        {
            return JsonDocument.Parse(body).RootElement.TryGetProperty("message", out var message) ? message.GetString() : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public void Dispose() => http.Dispose();
}
