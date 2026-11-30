using System.Diagnostics;
using Xunit.Abstractions;

namespace MultiExplorer.Tests;

[Collection(nameof(ThemePaletteCollection))]
public sealed class SelectedPerformanceBenchmarks(ITestOutputHelper output)
{
    [Fact]
    [Trait("Category", "Performance")]
    public async Task CompareEnumerationAndSmallFolderRefreshWorkloads()
    {
        string root = Directory.CreateTempSubdirectory("MultiExplorer.SelectedPerformance.").FullName;
        try
        {
            await Task.Run(() =>
            {
                for (int index = 0; index < 5000; index++)
                    File.WriteAllText(Path.Combine(root, $"file-{index:D5}.txt"), "fixture");
            });
            var options = new EnumerationOptions { AttributesToSkip = 0, IgnoreInaccessible = false };
            long ReferenceEnumeration()
            {
                long checksum = 0;
                foreach (FileSystemInfo item in new DirectoryInfo(root).EnumerateFileSystemInfos("*", options))
                    checksum = unchecked(checksum + item.FullName.Length + ((FileInfo)item).Length + item.LastWriteTimeUtc.Ticks);
                return checksum;
            }
            long DirectEnumeration()
            {
                long checksum = 0;
                foreach (FileSystemMetadata item in FileSystemMetadata.Enumerate(root, options))
                    checksum = unchecked(checksum + item.FullPath.Length + item.Length + item.LastWriteTimeUtc.Ticks);
                return checksum;
            }
            Assert.Equal(ReferenceEnumeration(), DirectEnumeration());
            (Measurement oldEnumeration, Measurement directEnumeration) = MeasurePair(
                "FileInfo enumeration", () => _ = ReferenceEnumeration(),
                "Direct enumeration", () => _ = DirectEnumeration());

            DirectorySnapshot before = DirectorySnapshotCache.LoadSnapshot(root, default);
            string changed = Path.Combine(root, "file-02500.txt");
            await File.WriteAllTextAsync(changed, "updated contents are longer");
            DirectorySnapshot? full = null, incremental = null;
            (Measurement fullRefresh, Measurement incrementalRefresh) = MeasurePair(
                "Full folder refresh", () => full = DirectorySnapshotCache.LoadSnapshot(root, default),
                "One-entry incremental refresh", () => incremental = DirectorySnapshotChanges.Apply(before, [changed], default));
            Assert.Equal(full!.Items.OrderBy(item => item.Name, StringComparer.Ordinal),
                incremental!.Items.OrderBy(item => item.Name, StringComparer.Ordinal));
            var result = new
            {
                Entries = 5000, Samples = 7, Runtime = Environment.Version.ToString(),
                EnumerationReference = oldEnumeration, EnumerationDirect = directEnumeration,
                RefreshFull = fullRefresh, RefreshIncremental = incrementalRefresh,
                Scope = "Warm local component workloads; excludes fixture creation, sorting, UI binding and painting.",
            };
            string json = System.Text.Json.JsonSerializer.Serialize(result,
                new System.Text.Json.JsonSerializerOptions { WriteIndented = true });
            output.WriteLine(json);
            string? report = Environment.GetEnvironmentVariable("MULTIEXPLORER_PERFORMANCE_REPORT");
            if (!string.IsNullOrWhiteSpace(report)) await File.WriteAllTextAsync(report, json);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    private (Measurement First, Measurement Second) MeasurePair(string firstName, Action first,
        string secondName, Action second)
    {
        first(); second();
        var firstSamples = new List<Measurement>();
        var secondSamples = new List<Measurement>();
        for (int index = 0; index < 7; index++)
        {
            if (index % 2 == 0) { firstSamples.Add(Measure(first)); secondSamples.Add(Measure(second)); }
            else { secondSamples.Add(Measure(second)); firstSamples.Add(Measure(first)); }
        }
        Measurement a = Median(firstSamples), b = Median(secondSamples);
        output.WriteLine($"{firstName}: {a.Milliseconds:F3} ms; {a.AllocatedBytes:N0} bytes.");
        output.WriteLine($"{secondName}: {b.Milliseconds:F3} ms; {b.AllocatedBytes:N0} bytes.");
        return (a, b);
    }

    private static Measurement Measure(Action work)
    {
        long allocated = GC.GetAllocatedBytesForCurrentThread();
        long started = Stopwatch.GetTimestamp();
        work();
        return new(Stopwatch.GetElapsedTime(started).TotalMilliseconds,
            GC.GetAllocatedBytesForCurrentThread() - allocated);
    }

    private static Measurement Median(List<Measurement> values) => new(
        values.Select(value => value.Milliseconds).Order().ElementAt(values.Count / 2),
        values.Select(value => value.AllocatedBytes).Order().ElementAt(values.Count / 2));

    private sealed record Measurement(double Milliseconds, long AllocatedBytes);
}
