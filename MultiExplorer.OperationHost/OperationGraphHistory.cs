namespace MultiExplorer;

/// <summary>Retains the whole transfer at a bounded, progressively coarser resolution.</summary>
internal sealed class OperationGraphHistory
{
    internal const int MaximumBuckets = 512;
    private readonly List<Bucket> _buckets = new(MaximumBuckets);
    private long _samplesPerBucket = 1;
    private OperationGraphSample _first;
    private OperationGraphSample _latest;

    internal bool IsEmpty => _buckets.Count == 0;

    internal void Add(double rate, long elapsedMilliseconds)
    {
        double elapsed = IsEmpty ? 0
            : _latest.ElapsedMilliseconds + Math.Max(1, elapsedMilliseconds);
        var sample = new OperationGraphSample(rate, elapsed);
        if (IsEmpty)
            _first = sample;
        _latest = sample;

        if (_buckets.Count == MaximumBuckets && _buckets[^1].Count == _samplesPerBucket)
        {
            // Merge adjacent intervals across the entire history. Keeping their
            // sums and counts avoids overweighting a partially filled interval.
            for (int index = 0; index < _buckets.Count / 2; index++)
                _buckets[index] = _buckets[index * 2].Merge(_buckets[index * 2 + 1]);
            _buckets.RemoveRange(MaximumBuckets / 2, MaximumBuckets / 2);
            _samplesPerBucket *= 2;
        }

        var bucket = new Bucket(rate, elapsed, 1);
        if (IsEmpty || _buckets[^1].Count == _samplesPerBucket)
            _buckets.Add(bucket);
        else
            _buckets[^1] = _buckets[^1].Merge(bucket);
    }

    internal IReadOnlyList<OperationGraphSample> GetSamples()
    {
        if (IsEmpty)
            return [];

        var samples = new List<OperationGraphSample>(_buckets.Count + 2) { _first };
        foreach (Bucket bucket in _buckets)
        {
            double elapsed = bucket.ElapsedTotal / bucket.Count;
            if (elapsed > _first.ElapsedMilliseconds && elapsed < _latest.ElapsedMilliseconds)
                samples.Add(new OperationGraphSample(bucket.RateTotal / bucket.Count, elapsed));
        }
        if (_latest.ElapsedMilliseconds > _first.ElapsedMilliseconds)
            samples.Add(_latest);
        return samples;
    }

    internal int CopySamples(Span<OperationGraphSample> destination)
    {
        if (IsEmpty) return 0;
        if (destination.Length < _buckets.Count + 2)
            throw new ArgumentException("The sample buffer is too small.", nameof(destination));
        int count = 0;
        destination[count++] = _first;
        foreach (Bucket bucket in _buckets)
        {
            double elapsed = bucket.ElapsedTotal / bucket.Count;
            if (elapsed > _first.ElapsedMilliseconds && elapsed < _latest.ElapsedMilliseconds)
                destination[count++] = new(bucket.RateTotal / bucket.Count, elapsed);
        }
        if (_latest.ElapsedMilliseconds > _first.ElapsedMilliseconds)
            destination[count++] = _latest;
        return count;
    }

    internal void Clear()
    {
        _buckets.Clear();
        _samplesPerBucket = 1;
        _first = default;
        _latest = default;
    }

    private readonly record struct Bucket(double RateTotal, double ElapsedTotal, long Count)
    {
        internal Bucket Merge(Bucket other) => new(
            RateTotal + other.RateTotal, ElapsedTotal + other.ElapsedTotal, Count + other.Count);
    }
}

internal readonly record struct OperationGraphSample(double Rate, double ElapsedMilliseconds);
