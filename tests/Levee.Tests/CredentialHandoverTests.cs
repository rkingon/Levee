using System.Text.Json;

namespace Levee.Tests;

/// <summary>
/// Where a long step's handover reads, held as a dispatched call's caller is; and what a long step answers, refused where it
/// carries what was handed in it.
/// </summary>
public sealed class CredentialHandoverTests
{
    private static WorkScope In(string tenant) => new(tenant, ReadOnly: false);

    [Fact]
    public void A_steps_read_is_where_its_process_is_held_and_refused_where_its_caller_never_acts()
    {
        var held = new Restored("ada");
        Dispatcher.Confine(held, In("acme"));
        var guest = new JobPrincipal("guest-1", System: false) { Guest = true };
        Dispatcher.Confine(guest, In("acme"));
        var limited = new Restored("bea");
        CredentialLimits.Keep(limited, new HashSet<string>(["member"]), "rocket");
        Dispatcher.Confine(limited, In("acme"));
        var stray = new Restored("cy");

        Assert.Equal(In("acme"), Dispatcher.HandoverScope("CliRuns's credential", held, In("acme")).Value);
        Assert.Equal(LeveeErrors.GuestElsewhere, Dispatcher.HandoverScope("CliRuns's credential", guest, In("acme")).Error?.Code);
        Assert.Equal(LeveeErrors.ScopeViolation, Dispatcher.HandoverScope("CliRuns's credential", limited, In("acme")).Error?.Code);
        // A member never across every scope; a process held somewhere never read elsewhere, nor a run never held read somewhere.
        Assert.Equal(LeveeErrors.NotAMember, Dispatcher.HandoverScope("CliRuns's credential", held, null).Error?.Code);
        Assert.Equal(LeveeErrors.ScopeViolation, Dispatcher.HandoverScope("CliRuns's credential", held, In("rocket")).Error?.Code);
        Assert.Equal(LeveeErrors.ScopeViolation, Dispatcher.HandoverScope("CliRuns's credential", stray, In("acme")).Error?.Code);
        Assert.True(Dispatcher.HandoverScope("CliRuns's credential", new SystemPrincipal("cron"), null).Value.Platform);
    }

    private static LongStep Step(params (string Member, string Value)[] handed)
    {
        var step = new LongStep(new SystemPrincipal("cron"), null, typeof(object), new object(), "run",
            new ProcessRun("jobs", 1, (_, _) => Task.CompletedTask, null), CancellationToken.None) { Process = "CliRuns" };
        step.Hand(handed);
        return step;
    }

    private static byte[] Wire<T>(T value) => JsonSerializer.SerializeToUtf8Bytes(value, LeveeJson.Options);

    [Fact]
    public void A_steps_answer_is_refused_where_any_string_or_name_in_it_is_or_holds_a_handed_secret()
    {
        var step = Step(("Secret", "sk_live_0123456789"), ("Pin", "4821"));

        Assert.Equal("Secret", step.Carried(Wire(new { Artifact = "ran with sk_live_0123456789" })));
        Assert.Equal("Secret", step.Carried(Wire(new Dictionary<string, int> { ["sk_live_0123456789"] = 1 })));
        Assert.Equal("Pin", step.Carried(Wire(new { Code = "4821" })));
        Assert.Equal("Pin", step.Carried(Wire(new[] { "a", "4821" })));
        // Shorter than a key that can be told from text, it's refused only whole.
        Assert.Null(step.Carried(Wire(new { Build = "build 48210 done" })));
        Assert.Null(step.Carried(Wire(new { Artifact = "ran", Count = 4821 })));

        step.Forget();
        Assert.Null(step.Carried(Wire(new { Artifact = "ran with sk_live_0123456789" })));
    }

    [Fact]
    public void A_step_that_ends_is_no_longer_running_and_its_live_token_is_cancelled()
    {
        var step = Step();
        Assert.True(step.Running);

        step.End();

        Assert.False(step.Running);
        Assert.True(step.Live.IsCancellationRequested);
    }

    [Fact]
    public void A_handed_credential_is_never_written()
    {
        var handed = new HandedCredential<HandedProbe>("public.cli/1", new Dictionary<string, string> { ["Key"] = "k" }, () => true);

        Assert.Throws<JsonException>(() => JsonSerializer.Serialize(new { handed }, LeveeJson.Options));
        Assert.Equal("[handed HandedProbe of public.cli/1]", handed.ToString());
    }

    [Fact]
    public void A_handed_credential_reads_only_what_it_was_selected_for_and_nothing_once_its_call_ends()
    {
        var live = true;
        var handed = new HandedCredential<HandedProbe>("public.cli/1", new Dictionary<string, string> { ["Key"] = "k" }, () => live);

        Assert.Equal("k", handed.Of(c => c.Key));
        Assert.StartsWith("public.cli/1 read Account of a handed HandedProbe, which it didn't select", Assert.Throws<ArgumentException>(() => handed.Of(c => c.Account)).Message, StringComparison.Ordinal);
        live = false;
        Assert.StartsWith("A HandedProbe handed from public.cli/1 was read after its call ended", Assert.Throws<InvalidOperationException>(() => handed.Of(c => c.Key)).Message, StringComparison.Ordinal);
    }
}

[Credential]
public sealed partial record HandedProbe(string Account, [property: Secret] string Key);
