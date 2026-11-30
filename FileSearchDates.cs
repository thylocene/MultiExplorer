using System.Globalization;

namespace MultiExplorer;

internal sealed record SearchDateLimit(DateTime Value, bool IncludeTime = false)
{
    // Compare local wall-clock times, as displayed in Explorer. The UI exposes
    // seconds, so an inclusive upper limit includes that entire second/day.
    internal DateTime Lower => DateTime.SpecifyKind(IncludeTime
        ? Value.AddTicks(-(Value.Ticks % TimeSpan.TicksPerSecond)) : Value.Date,
        DateTimeKind.Unspecified);
    internal DateTime Upper => Lower.AddTicks(IncludeTime
        ? TimeSpan.TicksPerSecond - 1 : TimeSpan.TicksPerDay - 1);
    internal string DisplayText => Lower.ToString(IncludeTime ? "d/MM/yyyy HH:mm:ss" : "d/MM/yyyy",
        CultureInfo.CurrentCulture);
}

internal sealed class SearchDateRange
{
    internal SearchDateLimit? OnOrAfter { get; }
    internal SearchDateLimit? OnOrBefore { get; }
    internal bool IsEnabled => OnOrAfter is not null || OnOrBefore is not null;

    internal SearchDateRange(string field, SearchDateLimit? onOrAfter, SearchDateLimit? onOrBefore)
    {
        ArgumentNullException.ThrowIfNull(field);
        if (onOrAfter is not null && onOrBefore is not null && onOrAfter.Lower > onOrBefore.Upper)
            throw new ArgumentException($"{field}: On or After must not be later than On or Before.");
        OnOrAfter = onOrAfter;
        OnOrBefore = onOrBefore;
    }

    internal bool Matches(DateTime value) =>
        (OnOrAfter is null || value >= OnOrAfter.Lower)
        && (OnOrBefore is null || value <= OnOrBefore.Upper);

    internal string Describe(string field) => $"{field}: " + string.Join("; ",
        new[] { OnOrAfter is null ? null : $"on or after {OnOrAfter.DisplayText}",
            OnOrBefore is null ? null : $"on or before {OnOrBefore.DisplayText}" }
        .Where(value => value is not null));
}

internal sealed record FileSearchDates(SearchDateRange Modified, SearchDateRange Created,
    SearchDateRange LastAccessed)
{
    internal bool IsEnabled => Modified.IsEnabled || Created.IsEnabled || LastAccessed.IsEnabled;

    internal bool Matches(FileInfo file)
    {
        ArgumentNullException.ThrowIfNull(file);
        // Read timestamps before opening the file for content matching, which
        // can itself update Last Accessed on some filesystems.
        return (!Modified.IsEnabled || Modified.Matches(file.LastWriteTime))
            && (!Created.IsEnabled || Created.Matches(file.CreationTime))
            && (!LastAccessed.IsEnabled || LastAccessed.Matches(file.LastAccessTime));
    }

    internal bool Matches(FileSystemMetadata file) =>
        (!Modified.IsEnabled || Modified.Matches(file.LastWriteTimeUtc.ToLocalTime()))
        && (!Created.IsEnabled || Created.Matches(file.CreationTimeUtc.ToLocalTime()))
        && (!LastAccessed.IsEnabled || LastAccessed.Matches(file.LastAccessTimeUtc.ToLocalTime()));

    internal IEnumerable<string> Descriptions()
    {
        if (Modified.IsEnabled) yield return Modified.Describe("Modified");
        if (Created.IsEnabled) yield return Created.Describe("Created");
        if (LastAccessed.IsEnabled) yield return LastAccessed.Describe("Last Accessed");
    }
}
