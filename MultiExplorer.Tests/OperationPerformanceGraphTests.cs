extern alias OperationHost;
using System.Reflection;
using Host = OperationHost::MultiExplorer;

namespace MultiExplorer.Tests;

[Collection(nameof(ThemePaletteCollection))]
public sealed class OperationPerformanceGraphTests
{
    [Fact]
    public Task RateTargetChangeDoesNotImmediatelyReverseThePaintedVelocityAsync() => OnStaAsync(() =>
    {
        using var graph = new Host.OperationPerformanceGraph();
        graph.SetRate(100);
        graph.AdvanceAnimation(4_000);
        double before = graph.DisplayedRate;
        graph.SetRate(0);
        graph.AdvanceAnimation(1);
        Assert.InRange(Math.Abs(graph.DisplayedRate - before), 0, .01);
        for (int frame = 0; frame < 80; frame++) graph.AdvanceAnimation(16);
        Assert.InRange(graph.DisplayedRate, 0, 1);
    });

    [Fact]
    public Task RateAnimationAndHistoryDoNotDependOnFrameCadenceAsync() => OnStaAsync(() =>
    {
        using var regular = new Host.OperationPerformanceGraph();
        using var delayed = new Host.OperationPerformanceGraph();
        foreach (double rate in new[] { 100D, 30, 90, 0, 60 })
        {
            regular.SetRate(rate);
            delayed.SetRate(rate);
            for (int frame = 0; frame < 10; frame++) regular.AdvanceAnimation(16);
            delayed.AdvanceAnimation(160);
            Assert.Equal(regular.DisplayedRate, delayed.DisplayedRate, precision: 9);
            IReadOnlyList<Host.OperationGraphSample> expected = GetHistory(regular).GetSamples();
            IReadOnlyList<Host.OperationGraphSample> actual = GetHistory(delayed).GetSamples();
            Assert.Equal(expected.Count, actual.Count);
            for (int index = 0; index < expected.Count; index++)
            {
                Assert.Equal(expected[index].ElapsedMilliseconds, actual[index].ElapsedMilliseconds, precision: 8);
                Assert.Equal(expected[index].Rate, actual[index].Rate, precision: 8);
            }
        }
    });

    [Fact]
    public Task NewRatePeaksHaveHeadroomAndCannotClipTheRetainedHistoryAsync() => OnStaAsync(() =>
    {
        using var graph = new Host.OperationPerformanceGraph();
        graph.SetRate(100);
        graph.AdvanceAnimation(4_000);
        double maximum = GetDouble(graph, "_displayMaximum");
        Assert.True(maximum >= graph.DisplayedRate * 1.1);
        graph.SetRate(20);
        for (int frame = 0; frame < 100; frame++)
        {
            graph.AdvanceAnimation(16);
            Assert.InRange(graph.DisplayedRate, 0, 100);
            Assert.True(GetDouble(graph, "_displayMaximum") >= maximum);
            Assert.All(GetHistory(graph).GetSamples(), sample =>
                Assert.InRange(sample.Rate, 0, GetDouble(graph, "_displayMaximum")));
        }
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task BurstyTransferProducesRenderedEvidenceAndBoundedRatesAsync(bool dark) => OnStaAsync(() =>
    {
        Host.ApplicationTheme previous = Host.ThemeManager.Current;
        try
        {
            Host.ThemeManager.SetCurrent(dark ? Host.ApplicationTheme.Dark : Host.ApplicationTheme.Light);
            using var graph = new Host.OperationPerformanceGraph { Size = new(803, 180) };
            double[] targets = [40, 90, 55, 110, 35, 80, 45, 100];
            var rates = new List<double>();
            double totalVariation = 0;
            double accelerationVariation = 0;
            double lastDelta = 0;
            for (int frame = 0; frame < 1_200; frame++)
            {
                if (frame % 8 == 0) graph.SetRate(targets[frame / 8 % targets.Length]);
                double before = graph.DisplayedRate;
                graph.AdvanceAnimation(16);
                graph.SetCompletionPercentage(5 + frame * 90D / 1_199, animate: false);
                Assert.InRange(graph.DisplayedRate, 0, targets.Max());
                double delta = graph.DisplayedRate - before;
                totalVariation += Math.Abs(delta);
                accelerationVariation += Math.Abs(delta - lastDelta);
                lastDelta = delta;
                rates.Add(graph.DisplayedRate);
            }
            if (Environment.GetEnvironmentVariable("MULTIEXPLORER_GRAPH_CAPTURE") is { Length: > 0 } capture)
            {
                Directory.CreateDirectory(capture);
                string name = dark ? "dark" : "light";
                using Bitmap image = Render(graph);
                image.Save(Path.Combine(capture, $"bursty-copy-{name}.png"));
                File.WriteAllText(Path.Combine(capture, $"bursty-copy-{name}.json"),
                    System.Text.Json.JsonSerializer.Serialize(new { TotalVariation = totalVariation,
                        AccelerationVariation = accelerationVariation, Rates = rates }));
            }
        }
        finally { Host.ThemeManager.SetCurrent(previous); }
    });

    [Fact]
    public Task HiddenAndPausedGraphsStopTheirTimerAsync() => OnStaAsync(() =>
    {
        using var graph = new Host.OperationPerformanceGraph();
        _ = graph.Handle;
        var timer = (System.Windows.Forms.Timer)typeof(Host.OperationPerformanceGraph)
            .GetField("_animationTimer", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(graph)!;
        Assert.True(timer.Enabled);
        graph.SetPaused(true);
        Assert.False(timer.Enabled);
        graph.Visible = false;
        graph.SetPaused(false);
        Assert.False(timer.Enabled);
        graph.Visible = true;
        Assert.True(timer.Enabled);
    });

    [Fact]
    public Task ProgressUpdate_DoesNotJumpThePaintedEdgeAsync() => OnStaAsync(() =>
    {
        using var graph = new Host.OperationPerformanceGraph { Size = new Size(643, 123) };
        graph.SetPaused(true);
        graph.SetCompletionPercentage(20);
        graph.SetPaused(false);
        using Bitmap before = Render(graph);
        graph.SetCompletionPercentage(21);
        using Bitmap afterUpdate = Render(graph);
        Assert.Equal(ScanLine(before, 115), ScanLine(afterUpdate, 115));
    });

    [Fact]
    public Task FractionalWorkProgress_IsVisibleWithinOneCaptionPercentageAsync() => OnStaAsync(() =>
    {
        using var row = new Host.OperationProgressRow(Guid.NewGuid()) { Width = 710 };
        var state = new Host.FileOperationState
        {
            Kind = Host.FileOperationKind.Copy, Status = Host.FileOperationStatus.Paused,
            Phase = Host.FileOperationPhase.Transferring, TotalWork = 10_000,
            WorkCompleted = 2_001, TotalItems = 1, ItemCountIsComplete = true,
        };
        row.UpdateState(state);
        var graph = row.Controls.OfType<Host.OperationPerformanceGraph>().Single();
        using Bitmap before = Render(graph);
        state.WorkCompleted = 2_009;
        row.UpdateState(state);
        using Bitmap after = Render(graph);
        Assert.False(ScanLine(before, before.Height - 8).SequenceEqual(ScanLine(after, after.Height - 8)),
            "The graph still rounds fractional work to a whole-percent edge.");
    });

    private static int[] ScanLine(Bitmap bitmap, int y) => Enumerable.Range(1, bitmap.Width - 3)
        .Select(x => bitmap.GetPixel(x, y).ToArgb()).ToArray();

    [Theory]
    [InlineData(false, 1F)]
    [InlineData(true, 1.5F)]
    [InlineData(false, 2F)]
    [InlineData(true, 2.5F)]
    public Task AnimatedEdges_MoveTogetherWithoutWholePercentStepsAsync(bool dark, float scale) => OnStaAsync(() =>
    {
        Host.ApplicationTheme previous = Host.ThemeManager.Current;
        try
        {
            Host.ThemeManager.SetCurrent(dark ? Host.ApplicationTheme.Dark : Host.ApplicationTheme.Light);
            using var graph = new Host.OperationPerformanceGraph { Size = new Size((int)(643 * scale), (int)(123 * scale)) };
            using var background = new Host.OperationPerformanceGraph { Size = graph.Size };
            graph.SetCompletionPercentage(20, animate: false);
            background.SetCompletionPercentage(20, animate: false);
            SetDisplayedRate(graph, .5);
            graph.SetRate(.5);
            SetDisplayedRate(background, .5);
            background.SetRate(.5);
            graph.SetCompletionPercentage(21);
            background.SetCompletionPercentage(21);
            double previousProgress = 20;
            for (int frame = 0; frame < 45; frame++)
            {
                graph.AdvanceAnimation(16);
                background.AdvanceAnimation(16);
                GetHistory(background).Clear();
                double progress = GetDouble(graph, "_completionPercentage");
                Assert.InRange(progress, previousProgress, 21);
                Assert.InRange((progress - previousProgress) * (graph.Width - 3) / 100, 0, 1.2);
                using Bitmap plotted = Render(graph);
                using Bitmap empty = Render(background);
                int[] historyColumns = Enumerable.Range(1, graph.Width - 3)
                    .Where(x => plotted.GetPixel(x, graph.Height - 8) != empty.GetPixel(x, graph.Height - 8)).ToArray();
                Assert.NotEmpty(historyColumns);
                Assert.Equal(1, historyColumns[0]);
                double edge = 1 + (graph.Width - 3) * progress / 100;
                Assert.InRange(historyColumns[^1], edge - 1.5, edge + .5);
                previousProgress = progress;
            }
            Assert.InRange(previousProgress, 20.99, 21);
        }
        finally { Host.ThemeManager.SetCurrent(previous); }
    });

    [Fact]
    public Task IrregularFrames_ProduceTheSameHistoryAndMotionAsync() => OnStaAsync(() =>
    {
        using var regular = new Host.OperationPerformanceGraph();
        using var irregular = new Host.OperationPerformanceGraph();
        for (int second = 0; second < 6; second++)
        {
            double rate = second < 3 ? 20 : 5;
            regular.SetRate(rate);
            irregular.SetRate(rate);
            regular.SetCompletionPercentage(10 + second);
            irregular.SetCompletionPercentage(10 + second);
            for (int tick = 0; tick < 62; tick++) regular.AdvanceAnimation(16);
            regular.AdvanceAnimation(8);
            foreach (int elapsed in new[] { 7, 31, 13, 149, 5, 295, 77, 23, 400 })
                irregular.AdvanceAnimation(elapsed);
            Assert.Equal(regular.DisplayedRate, irregular.DisplayedRate, precision: 9);
            Assert.Equal(GetDouble(regular, "_completionPercentage"), GetDouble(irregular, "_completionPercentage"), precision: 9);
            var expected = GetHistory(regular).GetSamples();
            var actual = GetHistory(irregular).GetSamples();
            Assert.Equal(expected.Count, actual.Count);
            for (int index = 0; index < expected.Count; index++)
            {
                Assert.Equal(expected[index].ElapsedMilliseconds, actual[index].ElapsedMilliseconds);
                Assert.Equal(expected[index].Rate, actual[index].Rate, precision: 9);
            }
        }
    });

    [Fact]
    public Task PauseHiddenResetAndCompletion_PreserveAnimationBoundariesAsync() => OnStaAsync(() =>
    {
        using var graph = new Host.OperationPerformanceGraph();
        graph.SetCompletionPercentage(40);
        graph.SetRate(100);
        graph.AdvanceAnimation(120);
        double progress = GetDouble(graph, "_completionPercentage");
        double rate = graph.DisplayedRate;
        var samples = GetHistory(graph).GetSamples().ToArray();
        graph.SetPaused(true);
        graph.AdvanceAnimation(5_000);
        Assert.Equal(progress, GetDouble(graph, "_completionPercentage"));
        Assert.Equal(rate, graph.DisplayedRate);
        Assert.Equal(samples, GetHistory(graph).GetSamples());
        graph.SetPaused(false);
        graph.Visible = false;
        graph.AdvanceAnimation(5_000);
        Assert.Equal(samples, GetHistory(graph).GetSamples());
        graph.Visible = true;
        graph.AdvanceAnimation(16);
        Assert.InRange(GetDouble(graph, "_completionPercentage"), progress, 40);
        graph.ResetRates();
        Assert.True(GetHistory(graph).IsEmpty);
        Assert.Equal(0, GetDouble(graph, "_historySampleElapsed"));
        graph.SetCompletionPercentage(100, animate: false);
        Assert.Equal(100, GetDouble(graph, "_completionPercentage"));
        graph.AdvanceAnimation(1_000);
        Assert.Equal(100, GetDouble(graph, "_completionPercentage"));
    });

    private static double GetDouble(Host.OperationPerformanceGraph graph, string name) =>
        (double)typeof(Host.OperationPerformanceGraph).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(graph)!;
    [Theory]
    [InlineData(false, 1F, 1)]
    [InlineData(true, 1F, 2)]
    [InlineData(false, 1.5F, 24)]
    [InlineData(true, 1.5F, 240)]
    [InlineData(false, 2F, 240)]
    [InlineData(true, 2F, 24)]
    [InlineData(false, 2.5F, 2)]
    [InlineData(true, 2.5F, 1)]
    public Task History_FitsCompletedAreaAsProgressAndSizeChangeAsync(
        bool dark, float scale, int sampleCount) => OnStaAsync(() =>
    {
        Host.ApplicationTheme previous = Host.ThemeManager.Current;
        try
        {
            Host.ThemeManager.SetCurrent(dark ? Host.ApplicationTheme.Dark : Host.ApplicationTheme.Light);
            using var graph = new Host.OperationPerformanceGraph
            {
                Size = new Size((int)(641 * scale), (int)(112 * scale)),
            };
            SetDisplayedRate(graph, .5);
            Host.OperationGraphHistory history = GetHistory(graph);
            foreach (bool paused in new[] { false, true })
            {
                graph.SetPaused(paused);
                foreach (int percentage in new[] { 0, 1, 25, 50, 99, 100 })
                    AssertHistoryFits(graph, history, sampleCount, percentage);

                graph.Width = (int)(427 * scale);
                AssertHistoryFits(graph, history, sampleCount, 50);
            }
        }
        finally { Host.ThemeManager.SetCurrent(previous); }
    });

    [Theory]
    [InlineData(24)]
    [InlineData(240)]
    public Task History_RescalesTheWholeWaveformIntoCompletedAreaAsync(int sampleCount) => OnStaAsync(() =>
    {
        using var graph = new Host.OperationPerformanceGraph { Size = new Size(643, 123) };
        graph.SetPaused(true);
        Host.OperationGraphHistory samples = GetHistory(graph);
        // A wide central peak must stay halfway through the completed area,
        // even before the history buffer is full. Merely clipping cannot do this.
        double[] history = Enumerable.Range(0, sampleCount)
            .Select(index => index >= sampleCount / 3 && index < sampleCount * 2 / 3 ? .9 : .2)
            .ToArray();
        foreach (int percentage in new[] { 25, 50, 100 })
        {
            graph.SetCompletionPercentage(percentage, animate: false);
            samples.Clear();
            using Bitmap background = Render(graph);
            foreach (double value in history)
                samples.Add(value, 33);
            using Bitmap plotted = Render(graph);
            int completedWidth = (graph.Width - 3) * percentage / 100;
            int scanY = graph.Height / 2;
            int[] peakColumns = Enumerable.Range(1, graph.Width - 3)
                .Where(x => plotted.GetPixel(x, scanY) != background.GetPixel(x, scanY))
                .ToArray();
            Assert.NotEmpty(peakColumns);
            double center = (peakColumns[0] + peakColumns[^1]) / 2D;
            Assert.InRange(center, 1 + completedWidth * .45, 1 + completedWidth * .55);
            Assert.InRange(peakColumns[^1] - peakColumns[0], completedWidth * .1, completedWidth * .6);
        }
    });

    private static void AssertHistoryFits(Host.OperationPerformanceGraph graph,
        Host.OperationGraphHistory history, int sampleCount, int percentage)
    {
        graph.SetCompletionPercentage(percentage, animate: false);
        history.Clear();
        using Bitmap background = Render(graph);
        for (int index = 0; index < sampleCount; index++)
            history.Add(.5, 33);
        using Bitmap plotted = Render(graph);
        // Compare actual painted pixels beneath the rate guide. A fractional
        // boundary has one antialiased column; fully covered/uncovered columns
        // still have to match exactly, including at zero and full completion.
        double edge = 1 + (graph.Width - 3) * percentage / 100D;
        int scanY = graph.Height - 8;
        for (int x = 1; x < graph.Width - 2; x++)
        {
            bool hasHistory = plotted.GetPixel(x, scanY) != background.GetPixel(x, scanY);
            if (percentage > 0 && x > edge - 1 && x < edge + .5)
                continue;
            Assert.True(hasHistory == (percentage > 0 && x < edge),
                $"History at x={x}, progress={percentage}%, samples={sampleCount}, size={graph.Size}.");
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task History_KeepsTheBeginningVisibleBeyondTheOldRollingWindowAsync(bool dark) => OnStaAsync(() =>
    {
        Host.ApplicationTheme previous = Host.ThemeManager.Current;
        try
        {
            Host.ThemeManager.SetCurrent(dark ? Host.ApplicationTheme.Dark : Host.ApplicationTheme.Light);
            using var graph = new Host.OperationPerformanceGraph { Size = new Size(643, 123) };
            using var emptyGraph = new Host.OperationPerformanceGraph { Size = graph.Size };
            emptyGraph.SetPaused(true);
            for (int frame = 1; frame <= 960; frame++)
            {
                graph.SetCompletionPercentage(frame * 100 / 960, animate: false);
                TickAtRate(graph, frame >= 120 && frame <= 240 ? .8 : .2);
                if (frame % 240 != 0)
                    continue;

                graph.SetPaused(true);
                emptyGraph.SetCompletionPercentage(frame * 100 / 960, animate: false);
                using Bitmap plotted = Render(graph);
                using Bitmap background = Render(emptyGraph);
                int[] peakColumns = Enumerable.Range(1, graph.Width - 3)
                    .Where(x => plotted.GetPixel(x, 60) != background.GetPixel(x, 60))
                    .ToArray();
                Assert.True(peakColumns.Length > 0,
                    $"The early speed peak disappeared after {frame} animation samples.");
                double center = (peakColumns[0] + peakColumns[^1]) / 2D;
                Assert.InRange(center, 640 * .15, 640 * .225);
                for (int x = 1; x <= 640; x++)
                {
                    bool hasHistory = plotted.GetPixel(x, 115) != background.GetPixel(x, 115);
                    Assert.True(hasHistory == (x <= frame * 640 / 960),
                        $"History edge at x={x} after {frame} animation samples.");
                }
                graph.SetPaused(false);
            }
        }
        finally { Host.ThemeManager.SetCurrent(previous); }
    });

    private static void TickAtRate(Host.OperationPerformanceGraph graph, double rate)
    {
        SetDisplayedRate(graph, rate);
        graph.SetRate(rate);
        graph.AdvanceAnimation(33);
    }

    private static Bitmap Render(Control control)
    {
        var bitmap = new Bitmap(control.Width, control.Height);
        control.DrawToBitmap(bitmap, control.ClientRectangle);
        return bitmap;
    }

    private static Host.OperationGraphHistory GetHistory(Host.OperationPerformanceGraph graph) =>
        (Host.OperationGraphHistory)typeof(Host.OperationPerformanceGraph)
            .GetField("_history", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(graph)!;

    private static void SetDisplayedRate(Host.OperationPerformanceGraph graph, double value) =>
        typeof(Host.OperationPerformanceGraph)
            .GetField("_displayedValue", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(graph, value);

    private static Task OnStaAsync(Action action)
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try { action(); completion.SetResult(); }
            catch (Exception ex) { completion.SetException(ex); }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return completion.Task;
    }
}
