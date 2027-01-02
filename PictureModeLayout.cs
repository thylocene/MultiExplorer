using System.Drawing;

namespace MultiExplorer;

/// <summary>
/// Masonry placement for picture mode: every tile has the same width, keeps its
/// picture's aspect ratio, and goes into the currently shortest column.
/// </summary>
internal static class PictureModeLayout
{
    // Keep extreme panoramas and strips usable as click targets.
    internal const float MinimumAspect = 0.2f;
    internal const float MaximumAspect = 4f;

    internal readonly record struct Result(Rectangle[] Tiles, int[] Columns, int ColumnCount, int ContentHeight);

    /// <param name="aspects">Height divided by width for each tile, in display order.</param>
    internal static Result Compute(ReadOnlySpan<float> aspects, int clientWidth, int tileWidth, int gap)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(tileWidth, 1);
        ArgumentOutOfRangeException.ThrowIfNegative(gap);
        int usable = Math.Max(tileWidth, clientWidth - gap * 2);
        int columnCount = Math.Max(1, (usable + gap) / (tileWidth + gap));
        int gridWidth = columnCount * tileWidth + (columnCount - 1) * gap;
        // Centre the grid so the spare width is shared by both edges.
        int left = Math.Max(gap, (clientWidth - gridWidth) / 2);

        var tiles = new Rectangle[aspects.Length];
        var columns = new int[aspects.Length];
        Span<int> heights = columnCount <= 256 ? stackalloc int[columnCount] : new int[columnCount];
        heights.Fill(gap);
        for (int index = 0; index < aspects.Length; index++)
        {
            int column = ShortestColumn(heights);
            float aspect = Math.Clamp(float.IsFinite(aspects[index]) && aspects[index] > 0 ? aspects[index] : 1f,
                MinimumAspect, MaximumAspect);
            int height = Math.Max(1, (int)MathF.Round(tileWidth * aspect));
            tiles[index] = new Rectangle(left + column * (tileWidth + gap), heights[column], tileWidth, height);
            columns[index] = column;
            heights[column] += height + gap;
        }

        int contentHeight = 0;
        foreach (int height in heights) contentHeight = Math.Max(contentHeight, height);
        return new Result(tiles, columns, columnCount, contentHeight);
    }

    /// <summary>
    /// Finds the tile directly above or below <paramref name="index"/> in its
    /// column, for Up and Down keyboard navigation. Returns -1 at the column end.
    /// </summary>
    internal static int Vertical(in Result layout, int index, bool down)
    {
        if ((uint)index >= (uint)layout.Tiles.Length) return -1;
        int column = layout.Columns[index];
        int top = layout.Tiles[index].Top;
        int best = -1;
        for (int candidate = 0; candidate < layout.Tiles.Length; candidate++)
        {
            if (layout.Columns[candidate] != column || candidate == index) continue;
            int candidateTop = layout.Tiles[candidate].Top;
            if (down ? candidateTop <= top : candidateTop >= top) continue;
            if (best < 0 || (down ? candidateTop < layout.Tiles[best].Top : candidateTop > layout.Tiles[best].Top))
                best = candidate;
        }
        return best;
    }

    private static int ShortestColumn(ReadOnlySpan<int> heights)
    {
        int shortest = 0;
        for (int column = 1; column < heights.Length; column++)
            if (heights[column] < heights[shortest]) shortest = column;
        return shortest;
    }

    internal static int HitTest(in Result layout, Point point)
    {
        ReadOnlySpan<Rectangle> tiles = layout.Tiles;
        for (int index = 0; index < tiles.Length; index++)
            if (tiles[index].Contains(point)) return index;
        return -1;
    }

}
