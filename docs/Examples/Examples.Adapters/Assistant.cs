using System.Diagnostics;
using System.Text.Json;
using Examples.Application;
using Levee;

namespace Examples.Adapters;

// begin-snippet: usage-adapter
// The CLI prints its answer, what it used and what that cost as JSON. The tokens are observed; the cost is recorded, so neither
// a step that fails after it nor a crash takes back what the vendor already counted.
[Meter("assistant.tokens.input", "{token}")]
[Meter("assistant.tokens.output", "{token}")]
[Meter("assistant.cost", "USD", Recorded = true)]
internal sealed class CliAssistant(IUsage usage) : IAssistant
{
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
        // Reported once the vendor counted it, whether or not the draft is any use. The vendor already spent it, so a report
        // that isn't recorded doesn't fail the draft: Levee logs it, counts it and says so in readiness.
        await usage.RecordAsync("assistant.tokens.input", answer.Usage.InputTokens, ct);
        await usage.RecordAsync("assistant.tokens.output", answer.Usage.OutputTokens, ct);
        // The CLI's cost is a binary double (0.0015531999999999998): read as a decimal, it's rounded once, to the
        // millionth of a dollar the app bills in, before it's reported.
        await usage.RecordAsync("assistant.cost", decimal.Round(answer.TotalCostUsd, 6, MidpointRounding.AwayFromZero), ct);
        return cli.ExitCode == 0 ? new Draft(answer.Result) : Error.Unavailable("assistant.failed", $"The assistant exited {cli.ExitCode}.");
    }

    private sealed record AssistantAnswer(string Result, decimal TotalCostUsd, AssistantUsed Usage);

    private sealed record AssistantUsed(long InputTokens, long OutputTokens);
}
// end-snippet
