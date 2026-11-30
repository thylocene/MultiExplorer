namespace MultiExplorer;

/// <summary>Selection is kept outside the virtual grid, including rows that are off screen.</summary>
internal sealed class CopyConflictSelection
{
    private readonly CopyPlan _plan;
    private readonly bool[] _source;
    private readonly bool[] _destination;
    internal bool SkipMatching { get; set; }
    internal IReadOnlyList<CopyConflict> Items => _plan.ConflictItems;
    internal int MatchingCount { get; }

    internal CopyConflictSelection(CopyPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        _plan = plan;
        _source = new bool[Items.Count];
        _destination = new bool[Items.Count];
        MatchingCount = Items.Count(item => item.SameDateAndSize);
    }

    internal bool IsSkipped(int row) => SkipMatching && Items[row].SameDateAndSize;
    internal bool IsSelected(int row, bool source) => !IsSkipped(row)
        && (source ? _source[row] : _destination[row]);
    internal void Select(int row, bool source, bool selected)
    {
        if (!IsSkipped(row)) (source ? _source : _destination)[row] = selected;
    }
    internal void SelectAll(bool source, bool selected)
    {
        for (int row = 0; row < Items.Count; row++) Select(row, source, selected);
    }

    internal CopyPlan CreatePlan()
    {
        var copies = new List<CopyCandidate>(_plan.NonConflictingItems);
        for (int row = 0; row < Items.Count; row++)
        {
            if (!IsSelected(row, source: true)) continue;
            CopyCandidate item = Items[row].Candidate;
            copies.Add(new(item.Source, item.Destination)
            {
                ItemCount = item.ItemCount, Bytes = item.Bytes,
                ReplaceExisting = !IsSelected(row, source: false),
                KeepBoth = IsSelected(row, source: false), IsDirectory = Items[row].Source.IsDirectory,
                UseShellCopy = item.UseShellCopy,
            });
        }
        return _plan with { ReviewedItems = copies };
    }
}
