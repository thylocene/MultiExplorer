extern alias OperationHost;
using Host = OperationHost::MultiExplorer;

namespace MultiExplorer.Tests;

public sealed class OperationGraphHistoryTests
{
    [Fact]
    public void ReusableBufferPreservesTheCompactedHistory()
    {
        var history = new Host.OperationGraphHistory();
        var buffer = new Host.OperationGraphSample[Host.OperationGraphHistory.MaximumBuckets + 2];
        Assert.Equal(0, history.CopySamples(buffer));
        for (int index = 0; index < 5000; index++) history.Add(index % 17, index % 3 + 1);
        int count = history.CopySamples(buffer);
        Assert.Equal(history.GetSamples(), buffer[..count]);
        history.Clear();
        Assert.Equal(0, history.CopySamples(buffer));
    }

    [Theory]
    [InlineData(513)]
    [InlineData(4_099)]
    [InlineData(250_000)]
    public void LongHistory_PreservesEndpointsAndEarlyPeakWithBoundedStorage(int count)
    {
        var history = new Host.OperationGraphHistory();
        for (int index = 0; index < count; index++)
        {
            double rate = index >= count / 10 && index < count / 5 ? .9 : .2;
            history.Add(index == 0 ? .1 : index == count - 1 ? .3 : rate, 33);
        }

        IReadOnlyList<Host.OperationGraphSample> samples = history.GetSamples();
        Assert.InRange(samples.Count, 3, Host.OperationGraphHistory.MaximumBuckets + 2);
        Assert.Equal(new Host.OperationGraphSample(.1, 0), samples[0]);
        Assert.Equal(new Host.OperationGraphSample(.3, (count - 1) * 33D), samples[^1]);
        double duration = samples[^1].ElapsedMilliseconds;
        Assert.Contains(samples, sample => sample.Rate > .8
            && sample.ElapsedMilliseconds >= duration * .1
            && sample.ElapsedMilliseconds <= duration * .2);
        for (int index = 1; index < samples.Count; index++)
            Assert.True(samples[index].ElapsedMilliseconds > samples[index - 1].ElapsedMilliseconds);
    }

    [Fact]
    public void Compaction_PreservesElapsedPositionsWithIrregularIntervalsAndAPartialTail()
    {
        var history = new Host.OperationGraphHistory();
        long elapsed = 0;
        for (int index = 0; index < 4_099; index++)
        {
            long interval = (index % 3) switch { 0 => 1, 1 => 9, _ => 90 };
            if (index > 0)
                elapsed += interval;
            history.Add(10 + elapsed * .01, interval);
        }

        IReadOnlyList<Host.OperationGraphSample> samples = history.GetSamples();
        Assert.Equal(0, samples[0].ElapsedMilliseconds);
        Assert.Equal(elapsed, samples[^1].ElapsedMilliseconds);
        Assert.All(samples, sample => Assert.Equal(
            10 + sample.ElapsedMilliseconds * .01, sample.Rate, precision: 8));
        Assert.True(samples[^2].ElapsedMilliseconds < samples[^1].ElapsedMilliseconds);
    }

    [Fact]
    public void Clear_StartsANewHistoryWithoutPreviousIntervalsOrRates()
    {
        var history = new Host.OperationGraphHistory();
        for (int index = 0; index < 4_099; index++)
            history.Add(1_000, 33);

        history.Clear();
        Assert.True(history.IsEmpty);
        Assert.Empty(history.GetSamples());
        history.Add(2, 100);
        history.Add(3, 7);
        Assert.Equal(new[] { new Host.OperationGraphSample(2, 0), new Host.OperationGraphSample(3, 7) },
            history.GetSamples());
    }
}
