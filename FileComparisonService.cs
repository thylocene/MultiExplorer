using System.Numerics;

namespace MultiExplorer;

internal sealed record FileComparisonContent(TextFileDocument? LeftText,
    TextFileDocument? RightText, BinaryComparisonResult? Binary);

internal sealed record BinaryComparisonResult(byte[] Left, byte[] Right,
    int[] ChangeRows, long DifferentBytes)
{
    internal DifferenceOverviewData Overview { get; init; } = DifferenceOverviewData.Empty;
    internal const int BytesPerRow = 16;
    internal const int AsciiStart = 50;
    internal int RowCount => (Math.Max(Left.Length, Right.Length) + BytesPerRow - 1) / BytesPerRow;

    internal ushort DifferenceMask(int row)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(row);
        int offset = checked(row * BytesPerRow);
        int count = Math.Min(BytesPerRow, Math.Max(Left.Length, Right.Length) - offset);
        ushort mask = 0;
        for (int index = 0; index < count; index++)
        {
            int position = offset + index;
            if (position >= Left.Length || position >= Right.Length || Left[position] != Right[position])
                mask |= (ushort)(1 << index);
        }
        return mask;
    }

    internal string FormatRow(int row, bool left)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(row);
        byte[] bytes = left ? Left : Right;
        int offset = checked(row * BytesPerRow);
        if (offset >= bytes.Length) return "";
        const string digits = "0123456789ABCDEF";
        Span<char> text = stackalloc char[67];
        text.Fill(' ');
        text[49] = '|';
        text[66] = '|';
        int count = Math.Min(BytesPerRow, bytes.Length - offset);
        for (int index = 0; index < count; index++)
        {
            byte value = bytes[offset + index];
            text[index * 3] = digits[value >> 4];
            text[index * 3 + 1] = digits[value & 15];
            text[AsciiStart + index] = value is >= 32 and <= 126 ? (char)value : '.';
        }
        return new string(text);
    }

    internal int FindChange(int currentRow, int direction)
    {
        if (ChangeRows.Length == 0) return -1;
        int index = Array.BinarySearch(ChangeRows, currentRow);
        index = direction > 0 ? index >= 0 ? index + 1 : ~index
            : index >= 0 ? index - 1 : ~index - 1;
        if (index < 0) index = ChangeRows.Length - 1;
        if (index >= ChangeRows.Length) index = 0;
        return ChangeRows[index];
    }
}

/// <summary>Load stable file snapshots, choosing text merge or a read-only hexadecimal comparison.</summary>
internal static class FileComparisonService
{
    internal const int MaximumBytes = 128 * 1024 * 1024;
    private static readonly HashSet<string> BinaryExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".bin", ".exe", ".dll", ".pdb", ".msi", ".zip", ".7z", ".rar", ".gz", ".png",
        ".jpg", ".jpeg", ".gif", ".bmp", ".ico", ".pdf", ".mp3", ".mp4", ".wav",
        ".woff", ".woff2", ".ttf", ".db", ".sqlite", ".docx", ".xlsx", ".pptx",
    };

    internal static Task<FileComparisonContent> LoadAsync(string leftPath, string rightPath,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(leftPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(rightPath);
        return Task.Run(async () =>
        {
            Task<byte[]> leftRead = ReadAsync(leftPath, cancellationToken);
            Task<byte[]> rightRead = ReadAsync(rightPath, cancellationToken);
            await Task.WhenAll(leftRead, rightRead).ConfigureAwait(false);
            byte[] left = await leftRead.ConfigureAwait(false);
            byte[] right = await rightRead.ConfigureAwait(false);
            if (!BinaryExtensions.Contains(Path.GetExtension(leftPath))
                && !BinaryExtensions.Contains(Path.GetExtension(rightPath))
                && TryDecode(leftPath, left, out TextFileDocument? leftText)
                && TryDecode(rightPath, right, out TextFileDocument? rightText))
                return new FileComparisonContent(leftText, rightText, null);
            return new FileComparisonContent(null, null, CompareBytes(left, right, cancellationToken));
        }, cancellationToken);
    }

    private static bool TryDecode(string path, byte[] bytes, out TextFileDocument? document)
    {
        document = null;
        if (bytes.Length > TextMergeFileService.MaximumBytes) return false;
        try
        {
            document = TextMergeFileService.Decode(Path.GetFullPath(path), bytes);
            return true;
        }
        catch (IOException)
        {
            // Decode is a pure in-memory operation. Unsupported encoding,
            // binary content or text-layout limits select the hex viewer.
            return false;
        }
    }

    private static async Task<byte[]> ReadAsync(string path, CancellationToken cancellationToken)
    {
        TextMergeFileService.ValidatePath(path);
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
            65536, FileOptions.Asynchronous | FileOptions.SequentialScan);
        if (stream.Length > MaximumBytes)
            throw new IOException("The comparison viewer supports files up to 128 MB each.");
        byte[] bytes = new byte[(int)stream.Length];
        await stream.ReadExactlyAsync(bytes, cancellationToken).ConfigureAwait(false);
        return bytes;
    }

    internal static BinaryComparisonResult CompareBytes(byte[] left, byte[] right,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(left);
        ArgumentNullException.ThrowIfNull(right);
        var result = new BinaryComparisonResult(left, right, [], 0);
        var starts = new List<int>();
        long differentBytes = 0;
        bool previousChanged = false;
        int regionStart = 0;
        int leftRows = (left.Length + BinaryComparisonResult.BytesPerRow - 1) / BinaryComparisonResult.BytesPerRow;
        int rightRows = (right.Length + BinaryComparisonResult.BytesPerRow - 1) / BinaryComparisonResult.BytesPerRow;
        var overview = new DifferenceOverviewBuilder(result.RowCount);
        const int rowsPerBlock = 256;
        int commonLength = Math.Min(left.Length, right.Length);
        for (int firstRow = 0; firstRow < result.RowCount; firstRow += rowsPerBlock)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int endRow = Math.Min(firstRow + rowsPerBlock, result.RowCount);
            int offset = firstRow * BinaryComparisonResult.BytesPerRow;
            int count = Math.Min(rowsPerBlock * BinaryComparisonResult.BytesPerRow,
                Math.Max(left.Length, right.Length) - offset);
            if (count <= commonLength - offset
                && left.AsSpan(offset, count).SequenceEqual(right.AsSpan(offset, count)))
            {
                // An equal block ends a preceding change region. Keep row-level
                // masks for differing blocks and bytes missing from either side.
                if (previousChanged) overview.AddRange(regionStart, firstRow, leftRows, rightRows);
                previousChanged = false;
                continue;
            }
            for (int row = firstRow; row < endRow; row++)
            {
                ushort mask = result.DifferenceMask(row);
                bool changed = mask != 0;
                if (changed && !previousChanged)
                {
                    starts.Add(row);
                    regionStart = row;
                }
                else if (!changed && previousChanged) overview.AddRange(regionStart, row, leftRows, rightRows);
                differentBytes += BitOperations.PopCount((uint)mask);
                previousChanged = changed;
            }
        }
        cancellationToken.ThrowIfCancellationRequested();
        if (previousChanged) overview.AddRange(regionStart, result.RowCount, leftRows, rightRows);
        return result with { ChangeRows = starts.ToArray(), DifferentBytes = differentBytes, Overview = overview.Build() };
    }
}
