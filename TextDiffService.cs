namespace MultiExplorer;

internal sealed record TextMergeLine(string Text, string Ending);
internal sealed record TextDiffBlock(int LeftStart, int LeftCount, int RightStart, int RightCount);
internal sealed record TextDiffRow(int? LeftIndex, int? RightIndex, int BlockIndex);
internal sealed record TextDiffResult(IReadOnlyList<TextDiffBlock> Blocks, IReadOnlyList<TextDiffRow> Rows);

/// <summary>A bounded Myers line diff. Work and trace storage are capped for interactive use.</summary>
internal static class TextDiffService
{
    internal const int MaximumLines = 20000;
    private const int MaximumEditDistance = 2048;

    internal static TextDiffResult Compare(IReadOnlyList<TextMergeLine> left,
        IReadOnlyList<TextMergeLine> right, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(left);
        ArgumentNullException.ThrowIfNull(right);
        if (left.Count > MaximumLines || right.Count > MaximumLines)
            throw new InvalidOperationException("Experimental comparison supports up to 20,000 lines per file.");

        var trace = new List<int[]>();
        long work = 0;
        int limit = Math.Min(left.Count + right.Count, MaximumEditDistance);
        for (int distance = 0; distance <= limit; distance++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int[] current = new int[distance * 2 + 1];
            int[]? previous = distance == 0 ? null : trace[^1];
            for (int diagonal = -distance; diagonal <= distance; diagonal += 2)
            {
                if (++work > 8_000_000)
                    throw TooDifferent();
                int x = previous is null ? 0
                    : diagonal == -distance || diagonal != distance
                        && previous[diagonal - 1 + distance - 1] < previous[diagonal + 1 + distance - 1]
                        ? previous[diagonal + 1 + distance - 1]
                        : previous[diagonal - 1 + distance - 1] + 1;
                int y = x - diagonal;
                while (x < left.Count && y < right.Count && SameLine(left[x], right[y]))
                {
                    x++;
                    y++;
                    if ((++work & 1023) == 0) cancellationToken.ThrowIfCancellationRequested();
                }
                current[diagonal + distance] = x;
                if (x >= left.Count && y >= right.Count)
                {
                    trace.Add(current);
                    return BuildResult(Backtrack(trace, left.Count, right.Count));
                }
            }
            trace.Add(current);
        }
        throw TooDifferent();
    }

    private static bool SameLine(TextMergeLine left, TextMergeLine right) =>
        left.Text == right.Text && (left.Ending.Length == 0) == (right.Ending.Length == 0);

    private static InvalidOperationException TooDifferent() => new(
        "These files have too many changes for the experimental viewer. Try a smaller file or a closer version.");

    private static List<char> Backtrack(List<int[]> trace, int x, int y)
    {
        var operations = new List<char>(x + y);
        for (int distance = trace.Count - 1; distance > 0; distance--)
        {
            int diagonal = x - y;
            int[] previous = trace[distance - 1];
            int previousDiagonal = diagonal == -distance || diagonal != distance
                && previous[diagonal - 1 + distance - 1] < previous[diagonal + 1 + distance - 1]
                ? diagonal + 1 : diagonal - 1;
            int previousX = previous[previousDiagonal + distance - 1];
            int previousY = previousX - previousDiagonal;
            while (x > previousX && y > previousY)
            {
                operations.Add('=');
                x--;
                y--;
            }
            if (x == previousX) { operations.Add('+'); y--; }
            else { operations.Add('-'); x--; }
        }
        while (x > 0 && y > 0) { operations.Add('='); x--; y--; }
        operations.Reverse();
        return operations;
    }

    private static TextDiffResult BuildResult(List<char> operations)
    {
        var blocks = new List<TextDiffBlock>();
        var rows = new List<TextDiffRow>();
        int left = 0, right = 0;
        for (int index = 0; index < operations.Count;)
        {
            if (operations[index] == '=')
            {
                rows.Add(new(left++, right++, -1));
                index++;
                continue;
            }
            int leftStart = left, rightStart = right;
            while (index < operations.Count && operations[index] != '=')
            {
                if (operations[index++] == '-') left++;
                else right++;
            }
            int leftCount = left - leftStart, rightCount = right - rightStart;
            int block = blocks.Count;
            blocks.Add(new(leftStart, leftCount, rightStart, rightCount));
            for (int offset = 0; offset < Math.Max(leftCount, rightCount); offset++)
                rows.Add(new(offset < leftCount ? leftStart + offset : null,
                    offset < rightCount ? rightStart + offset : null, block));
        }
        return new(blocks, rows);
    }
}

/// <summary>All edits remain in memory until an explicit save.</summary>
internal sealed class TextMergeBuffer
{
    private readonly Stack<TextMergeLine[]> _undo = [];
    private readonly Stack<TextMergeLine[]> _redo = [];
    internal TextMergeLine[] Lines { get; private set; }
    internal bool CanUndo => _undo.Count > 0;
    internal bool CanRedo => _redo.Count > 0;

    internal TextMergeBuffer(IReadOnlyList<TextMergeLine> lines)
    {
        ArgumentNullException.ThrowIfNull(lines);
        Lines = lines.ToArray();
    }

    internal void Apply(TextDiffBlock block, IReadOnlyList<TextMergeLine> source,
        bool destinationIsRight, string lineEnding)
    {
        ArgumentNullException.ThrowIfNull(block);
        ArgumentNullException.ThrowIfNull(source);
        ArgumentException.ThrowIfNullOrEmpty(lineEnding);
        int start = destinationIsRight ? block.RightStart : block.LeftStart;
        int count = destinationIsRight ? block.RightCount : block.LeftCount;
        int sourceStart = destinationIsRight ? block.LeftStart : block.RightStart;
        int sourceCount = destinationIsRight ? block.LeftCount : block.RightCount;
        var result = Lines.ToList();
        result.RemoveRange(start, count);
        result.InsertRange(start, source.Skip(sourceStart).Take(sourceCount)
            .Select(line => line with { Ending = line.Ending.Length == 0 ? "" : lineEnding }));
        if (result.Count > TextDiffService.MaximumLines)
            throw new InvalidOperationException("The merged draft would exceed the experimental 20,000-line limit.");
        // A formerly final line needs a separator when appending another block.
        for (int index = 0; index < result.Count - 1; index++)
            if (result[index].Ending.Length == 0) result[index] = result[index] with { Ending = lineEnding };
        _undo.Push(Lines);
        _redo.Clear();
        Lines = result.ToArray();
    }

    internal void Undo()
    {
        if (!_undo.TryPop(out TextMergeLine[]? lines)) return;
        _redo.Push(Lines);
        Lines = lines;
    }

    internal void Redo()
    {
        if (!_redo.TryPop(out TextMergeLine[]? lines)) return;
        _undo.Push(Lines);
        Lines = lines;
    }
}
