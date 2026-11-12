namespace MultiExplorer;

internal readonly record struct DifferenceOverviewBucket(
    int LeftFirst, int LeftLast, int RightFirst, int RightLast);

/// <summary>A bounded map of changed rows across the entire aligned comparison.</summary>
internal sealed class DifferenceOverviewData(int rowCount, DifferenceOverviewBucket[] buckets)
{
    internal static DifferenceOverviewData Empty { get; } = new(0, []);
    internal int RowCount { get; } = rowCount;
    internal IReadOnlyList<DifferenceOverviewBucket> Buckets { get; } = buckets;

    internal int FindNavigationRow(int row, bool left, int tolerance)
    {
        if (RowCount == 0) return -1;
        row = Math.Clamp(row, 0, RowCount - 1);
        int nearest = row, distance = int.MaxValue;
        foreach (DifferenceOverviewBucket bucket in Buckets)
        {
            int first = left ? bucket.LeftFirst : bucket.RightFirst;
            int last = left ? bucket.LeftLast : bucket.RightLast;
            if (first < 0) continue;
            int candidate = Math.Abs(row - first) <= Math.Abs(row - last) ? first : last;
            int delta = Math.Abs(candidate - row);
            if (delta <= tolerance && delta < distance)
            {
                nearest = candidate;
                distance = delta;
            }
        }
        return nearest;
    }

    internal static DifferenceOverviewData FromText(TextDiffResult comparison, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(comparison);
        var builder = new DifferenceOverviewBuilder(comparison.Rows.Count);
        for (int row = 0; row < comparison.Rows.Count; row++)
        {
            if ((row & 255) == 0) cancellationToken.ThrowIfCancellationRequested();
            TextDiffRow item = comparison.Rows[row];
            if (item.BlockIndex < 0) continue;
            builder.AddRange(row, row + 1,
                item.LeftIndex is null ? row : row + 1,
                item.RightIndex is null ? row : row + 1);
        }
        cancellationToken.ThrowIfCancellationRequested();
        return builder.Build();
    }
}

internal sealed class DifferenceOverviewBuilder(int rowCount)
{
    internal const int MaximumBuckets = 2048;
    private readonly int _rowsPerBucket = Math.Max(1, (rowCount + MaximumBuckets - 1) / MaximumBuckets);
    private DifferenceOverviewBucket[]? _buckets;

    internal void AddRange(int first, int end, int leftRows, int rightRows)
    {
        if (first >= end) return;
        _buckets ??= CreateBuckets();
        AddSide(first, Math.Min(end, leftRows), left: true);
        AddSide(first, Math.Min(end, rightRows), left: false);
    }

    private DifferenceOverviewBucket[] CreateBuckets()
    {
        var result = new DifferenceOverviewBucket[(rowCount + _rowsPerBucket - 1) / _rowsPerBucket];
        Array.Fill(result, new(-1, -1, -1, -1));
        return result;
    }

    private void AddSide(int first, int end, bool left)
    {
        if (first >= end) return;
        for (int index = first / _rowsPerBucket; index <= (end - 1) / _rowsPerBucket; index++)
        {
            int start = Math.Max(first, index * _rowsPerBucket);
            int last = Math.Min(end, (index + 1) * _rowsPerBucket) - 1;
            DifferenceOverviewBucket bucket = _buckets![index];
            _buckets[index] = left
                ? bucket with { LeftFirst = bucket.LeftFirst < 0 ? start : Math.Min(bucket.LeftFirst, start), LeftLast = Math.Max(bucket.LeftLast, last) }
                : bucket with { RightFirst = bucket.RightFirst < 0 ? start : Math.Min(bucket.RightFirst, start), RightLast = Math.Max(bucket.RightLast, last) };
        }
    }

    internal DifferenceOverviewData Build() => new(rowCount, _buckets ?? []);
}
