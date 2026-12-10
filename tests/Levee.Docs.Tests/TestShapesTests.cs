namespace Levee.Docs.Tests;

/// <summary>
/// A test fails for its own reasons when it waits out or races the wall clock, or hears another test's spans and measurements:
/// each such shape the source shows is refused here, naming its line and its fix.
/// </summary>
public sealed class TestShapesTests
{
    [Fact]
    public void No_test_waits_out_the_wall_clock_or_hears_another_tests_telemetry()
    {
        var found = TestShapes.InRepo();

        Assert.True(found.Count == 0, string.Join("\n", found));
    }

    [Fact]
    public void Every_exception_is_still_where_it_says()
    {
        var stale = TestShapes.Excepted.Keys
            .Where(e => !TestShapes.Find(e.Path, File.Exists(Repo.Path(e.Path)) ? Repo.Read(e.Path) : "").Any(f => f.Shape == e.Shape))
            .Select(e => $"{e.Path} no longer holds the {e.Shape} shape it's excepted for: remove it from TestShapes.Excepted.");

        Assert.Empty(stale);
    }

    [Fact]
    public void A_sleep_or_a_stopwatch_is_refused_at_its_line_with_its_fix()
    {
        const string Source = """
            public sealed class Slow
            {
                public void Waits() => Thread.Sleep(3000);

                public async Task Races()
                {
                    var clock = System.Diagnostics.Stopwatch.StartNew();
                    await Task.Yield();
                    Assert.True(clock.Elapsed < TimeSpan.FromSeconds(2));
                }

                public void Qualified() => System.Threading.Thread.Sleep(TimeSpan.FromSeconds(1));
            }
            """;

        var found = TestShapes.Find("tests/Sample.Tests/Slow.cs", Source).ToList();

        Assert.Equal([(TestShapes.WallClock, 3), (TestShapes.WallClock, 7), (TestShapes.WallClock, 12)], found.Select(f => (f.Shape, f.Line)));
        Assert.All(found, f => Assert.Contains("Fix: where the code under test takes a TimeProvider, give it a FakeTimeProvider", f.Message, StringComparison.Ordinal));
        Assert.StartsWith("tests/Sample.Tests/Slow.cs:3: Thread.Sleep waits out wall-clock time", found[0].ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void A_moved_clock_a_signal_a_poll_or_a_sleep_quoted_as_text_is_not()
    {
        const string Source = """"
            public sealed class Held
            {
                public async Task Moves(FakeTimeProvider clock, TaskCompletionSource reached)
                {
                    clock.Advance(TimeSpan.FromMinutes(5));
                    await reached.Task.WaitAsync(TimeSpan.FromSeconds(30));
                    while (!Done())
                    {
                        await Task.Delay(50);
                    }
                    await Task.Delay(Timeout.Infinite, CancellationToken.None);
                }

                private const string Analyzed = """class C { void M() => System.Threading.Thread.Sleep(1); System.Diagnostics.Stopwatch S; }""";

                private static bool Done() => true;
            }
            """";

        Assert.Empty(TestShapes.Find("tests/Sample.Tests/Held.cs", Source));
    }

    [Fact]
    public void A_listener_whose_member_compares_no_trace_is_refused()
    {
        const string Source = """
            public sealed class Everyone
            {
                public void Spans(ConcurrentQueue<Activity> heard)
                {
                    using var listener = new ActivityListener
                    {
                        ShouldListenTo = _ => true,
                        ActivityStopped = heard.Enqueue,
                    };
                    ActivitySource.AddActivityListener(listener);
                }

                public void Measurements(MeterListener metrics, ConcurrentQueue<double> heard)
                {
                    metrics.SetMeasurementEventCallback<double>((_, value, _, _) => heard.Enqueue(value));
                }
            }
            """;

        var found = TestShapes.Find("tests/Sample.Tests/Everyone.cs", Source).ToList();

        Assert.Equal([(TestShapes.Overheard, 10), (TestShapes.Overheard, 15)], found.Select(f => (f.Shape, f.Line)));
        Assert.All(found, f => Assert.Contains("Fix: hear spans through Traced", f.Message, StringComparison.Ordinal));
    }

    [Fact]
    public void A_listener_whose_member_reads_a_trace_but_never_compares_it_is_refused()
    {
        const string Source = """
            public sealed class Unused
            {
                private readonly Activity _root = new Activity("test").Start();

                public void Spans(ConcurrentQueue<Activity> heard)
                {
                    var trace = _root.TraceId;
                    using var listener = new ActivityListener { ShouldListenTo = _ => true, ActivityStopped = heard.Enqueue };
                    ActivitySource.AddActivityListener(listener);
                }
            }
            """;

        Assert.Equal([(TestShapes.Overheard, 9)], TestShapes.Find("tests/Sample.Tests/Unused.cs", Source).Select(f => (f.Shape, f.Line)));
    }

    [Fact]
    public void A_listener_held_to_the_tests_own_trace_is_not()
    {
        const string Source = """
            public sealed class Own : IDisposable
            {
                private readonly Activity _root = new Activity("test").SetIdFormat(ActivityIdFormat.W3C).Start();
                private readonly ActivityListener _spans;
                private readonly MeterListener _metrics = new();

                public Own(ConcurrentQueue<Activity> heard, ConcurrentQueue<double> measured)
                {
                    var trace = _root.TraceId;
                    _spans = new ActivityListener
                    {
                        ShouldListenTo = _ => true,
                        ActivityStopped = span =>
                        {
                            if (span.TraceId == trace)
                            {
                                heard.Enqueue(span);
                            }
                        },
                    };
                    ActivitySource.AddActivityListener(_spans);
                    _metrics.SetMeasurementEventCallback<double>((_, value, _, _) =>
                    {
                        if (Activity.Current?.TraceId == trace)
                        {
                            measured.Enqueue(value);
                        }
                    });
                }

                public void Dispose() => _spans.Dispose();
            }
            """;

        Assert.Empty(TestShapes.Find("tests/Sample.Tests/Own.cs", Source));
    }

    [Fact]
    public void An_exception_holds_for_its_own_shape_alone()
    {
        const string Path = "tests/Levee.IntegrationTests/Traced.cs";
        const string Source = """
            internal sealed class Traced
            {
                public Traced() => ActivitySource.AddActivityListener(new ActivityListener());

                public void Waits() => Thread.Sleep(10);
            }
            """;

        Assert.Equal([(TestShapes.WallClock, 5)], TestShapes.Refused(Path, Source).Select(f => (f.Shape, f.Line)));
    }
}
