using System.Diagnostics;
using System.Text.Json;
using Examples.Application;
using Levee;

namespace Examples.Adapters;

// begin-snippet: usage-adapter
// The CLI prints its answer and what it used as JSON. The tokens are observed; the cost, computed from the adapter's own price
// table, is recorded, so neither a step that fails after it nor a crash takes back what the vendor already counted.
[Meter("assistant.tokens.input", "{token}")]
[Meter("assistant.tokens.output", "{token}")]
[Meter("assistant.cost", "USD", Recorded = true)]
internal sealed class CliAssistant(IUsage usage) : IAssistant
{
    // Dollars per million tokens, as the vendor prices them.
    private const decimal InputPrice = 3m;
    private const decimal OutputPrice = 15m;

    private static readonly JsonSerializerOptions Snake = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };

    public async Task<Result<Draft>> DraftAsync(string prompt, CancellationToken ct)
    {
        using var cli = new Process { StartInfo = new ProcessStartInfo("assistant", ["--print", "--output-format", "json", prompt]) { RedirectStandardOutput = true } };
        cli.Start();
        AssistantAnswer answer;
        try
        {
            answer = await JsonSerializer.DeserializeAsync<AssistantAnswer>(cli.StandardOutput.BaseStream, Snake, ct)
                ?? throw new InvalidDataException("The assistant answered nothing.");
            await cli.WaitForExitAsync(ct);
        }
        catch (OperationCanceledException)
        {
            cli.Kill(entireProcessTree: true);
            await cli.WaitForExitAsync(CancellationToken.None);
            throw;
        }
        // Reported once the vendor counted it, whether or not the draft is any use.
        await usage.RecordAsync("assistant.tokens.input", answer.Usage.InputTokens, ct);
        await usage.RecordAsync("assistant.tokens.output", answer.Usage.OutputTokens, ct);
        var cost = decimal.Round((answer.Usage.InputTokens * InputPrice + answer.Usage.OutputTokens * OutputPrice) / 1_000_000m, 6, MidpointRounding.AwayFromZero);
        var recorded = await usage.RecordAsync("assistant.cost", cost, ct);
        if (!recorded.IsSuccess)
        {
            return recorded.Error;
        }
        return cli.ExitCode == 0 ? new Draft(answer.Result) : Error.Unavailable("assistant.failed", $"The assistant exited {cli.ExitCode}.");
    }

    private sealed record AssistantAnswer(string Result, AssistantUsed Usage);

    private sealed record AssistantUsed(long InputTokens, long OutputTokens);
}
// end-snippet
