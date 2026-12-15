using Levee;
using Levee.Client;

namespace Examples.Client;

public static class DeviceSignInExample
{
    // begin-snippet: device-sign-in
    // A CLI signing its person in: the code shown, the person's answer waited for, their token the client's bearer from then on.
    public static async Task<Result<DeviceTokens>> SignInAsync(Uri host, TextWriter screen, CancellationToken ct)
    {
        using var device = new LeveeDeviceSignIn(host, "notes-cli"); // the provider's address, its mount included
        var code = await device.StartAsync(ct);
        if (!code.IsSuccess)
        {
            return code.Error;
        }
        await screen.WriteLineAsync($"Open {code.Value.VerificationUri} and enter {code.Value.UserCode}.");
        return await device.WaitAsync(code.Value, ct);
    }
    // end-snippet
}
