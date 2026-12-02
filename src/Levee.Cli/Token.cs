namespace Levee.Cli;

/// <summary>
/// <c>dotnet levee token</c>: a Development token for a caller with no web to sign in through (curl, an MCP client), as a
/// web's Development sign-in makes one, each NAME=VALUE a claim the Host's <c>AddLeveeDevelopment()</c> reads.
/// </summary>
internal static class Token
{
    public static void Run(Args args, TextWriter output)
    {
        var claims = args.Positionals(0).Select(Claim).ToList();
        if (claims.Count == 0)
        {
            throw new CliException("dotnet levee token takes the claims the Host's principal is made from, each NAME=VALUE: dotnet levee token sub=<your-subject> tenant=<your-tenant>.");
        }
        try
        {
            output.WriteLine(DevelopmentToken.Make(claims));
        }
        catch (ArgumentException e)
        {
            throw new CliException($"{e.Message.Split(" (Parameter", 2)[0]} Fix: name each claim once, each with a value: dotnet levee token sub=<your-subject> tenant=<your-tenant>.");
        }
    }

    private static KeyValuePair<string, string> Claim(string given) =>
        given.IndexOf('=', StringComparison.Ordinal) is var at and > 0 && at < given.Length - 1
            ? new(given[..at], given[(at + 1)..])
            : throw new CliException($"'{given}' isn't a claim: each is NAME=VALUE, as the Host's principal reads it (sub=<your-subject>).");
}
