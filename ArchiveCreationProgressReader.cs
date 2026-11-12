using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace MultiExplorer;

internal static class ArchiveCreationProgressReader
{
    internal static async Task ReadAsync(TextReader reader, IProgress<ArchiveCreationProgress> progress,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(progress);
        char[] buffer = new char[4096];
        var line = new StringBuilder();
        string? item = null;
        int? percentage = null;
        ArchiveCreationProgress? latest = null;
        long lastReport = 0;
        while (await reader.ReadAsync(buffer.AsMemory(), cancellationToken).ConfigureAwait(false) is > 0 and var read)
        {
            for (int index = 0; index < read; index++)
            {
                char character = buffer[index];
                if (character is '\r' or '\n')
                {
                    ProcessLine();
                    line.Clear();
                }
                else if (character != '\b' && line.Length < 4096)
                    line.Append(character);
            }
        }
        ProcessLine();
        if (latest is not null) progress.Report(latest);

        void ProcessLine()
        {
            string value = line.ToString().Trim();
            int percent = value.IndexOf('%');
            int parsed = 0;
            bool hasPercentage = percent is > 0 and <= 3
                && int.TryParse(value.AsSpan(0, percent), NumberStyles.None, CultureInfo.InvariantCulture, out parsed)
                && parsed is >= 0 and <= 100;
            if (hasPercentage) percentage = parsed;
            int marker = value.IndexOf(" + ", StringComparison.Ordinal);
            int nameStart = value.StartsWith("+ ", StringComparison.Ordinal) ? 2 : marker >= 0 ? marker + 3 : -1;
            if (nameStart >= 0) item = value[nameStart..];
            if (!hasPercentage && nameStart < 0) return;
            latest = new(item is null ? "Compressing files and folders…" : "Compressing: " + item, percentage, item);
            if (lastReport != 0 && Stopwatch.GetElapsedTime(lastReport).TotalMilliseconds < 100 && percentage != 100) return;
            progress.Report(latest);
            lastReport = Stopwatch.GetTimestamp();
        }
    }
}
