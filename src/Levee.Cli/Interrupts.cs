using System.Runtime.InteropServices;

namespace Levee.Cli;

/// <summary>
/// A process a shell starts in the background without job control inherits SIGINT ignored, and the runtime then never
/// installs its own handler, so <c>dotnet levee dev &amp;</c> could be stopped by SIGTERM alone. Heard again here, as a run
/// at a terminal hears it; only before the runtime sets its signals up, which anything touching the console does.
/// </summary>
internal static class Interrupts
{
    private const int SigInt = 2;
    private const nint Default = 0;
    private const nint Ignored = 1;

    // Past every libc's struct sigaction; the handler is its first field on glibc, musl and Darwin alike.
    private const int ActionSize = 256;

    public static void Heard()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }
        var action = new byte[ActionSize];
        // Only an ignored SIGINT changes: a handler already there keeps its flags and mask.
        if (SigAction(SigInt, IntPtr.Zero, action) == 0 && MemoryMarshal.Read<nint>(action) == Ignored)
        {
            Signal(SigInt, Default);
        }
    }

    [DllImport("libc", EntryPoint = "sigaction")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static extern int SigAction(int signal, IntPtr act, [Out] byte[] oldAct);

    [DllImport("libc", EntryPoint = "signal")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static extern nint Signal(int signal, nint handler);
}
