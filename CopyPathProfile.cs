using System.Runtime.InteropServices;
using System.Text;

namespace MultiExplorer;

internal enum CopyStorageKind { Unsupported, Local, Network }
internal readonly record struct CopyVolumeFeatures(bool SupportsNamedStreams, bool IsReadOnly = false,
    bool IsSolidState = false);
internal readonly record struct CopyTransferLimits(int FileWorkers, int LargeFiles, int DirectoryWorkers)
{
    internal static CopyTransferLimits Create(bool network, bool sameVolume, int itemCount, ulong totalBytes,
        int processorCount, bool solidState = false)
    {
        int cpu = Math.Clamp(processorCount, 1, 16);
        if (network)
        {
            int workers = Math.Clamp(cpu, 2, 4);
            return new(workers, LargeFiles: 1, DirectoryWorkers: Math.Min(2, workers));
        }
        if (sameVolume)
        {
            bool manySmallFiles = itemCount >= 128
                && totalBytes / (ulong)Math.Max(1, itemCount) <= 512 * 1024;
            int workers = manySmallFiles ? Math.Min(solidState ? 4 : 2, cpu) : 1;
            return new(workers, LargeFiles: 1, DirectoryWorkers: 1);
        }
        bool mostlyLarge = itemCount > 0
            && totalBytes / (ulong)itemCount >= 16L * 1024 * 1024;
        int diffWorkers = mostlyLarge ? Math.Min(2, cpu) : Math.Clamp(cpu, 2, 4);
        return new(diffWorkers, LargeFiles: 1, DirectoryWorkers: Math.Min(2, diffWorkers));
    }
}

/// <summary>Resolve mappings and query filesystem capabilities once per volume,
/// per operation. Network queries belong on a worker, never the broker UI.</summary>
internal sealed class CopyPathProfile
{
    private readonly Dictionary<string, CopyRoot> _roots;
    internal bool CanFastCopy { get; }
    internal bool UsesNetwork { get; }
    internal bool UsesSameVolume { get; }
    internal bool UsesOnlySolidStateStorage { get; }
    internal bool DestinationSupportsNamedStreams { get; }

    private CopyPathProfile(Dictionary<string, CopyRoot> roots, string[] sources, string[] destinations)
    {
        _roots = roots;
        CanFastCopy = roots.Values.All(root => root.Kind != CopyStorageKind.Unsupported && root.Features.HasValue)
            && destinations.All(destination => GetRoot(destination).Features is { IsReadOnly: false });
        UsesNetwork = roots.Values.Any(root => root.Kind == CopyStorageKind.Network);
        UsesSameVolume = !UsesNetwork
            && sources.Select(GetRoot).Concat(destinations.Select(GetRoot))
                .Select(static root => root.ComparableRoot)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Count() == 1;
        DestinationSupportsNamedStreams = destinations.All(destination => GetRoot(destination).Features?.SupportsNamedStreams == true);
        UsesOnlySolidStateStorage = CanFastCopy && roots.Values.All(root =>
            root.Kind == CopyStorageKind.Local && root.Features is { IsSolidState: true });
    }

    internal static CopyPathProfile Create(FileOperationRequest request,
        Func<string, DriveType>? getDriveType = null,
        Func<string, string?>? getMappedRoot = null,
        Func<string, CopyVolumeFeatures?>? getVolumeFeatures = null)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.Destination);
        getDriveType ??= root => new DriveInfo(root).DriveType;
        getMappedRoot ??= ReadMappedRoot;
        getVolumeFeatures ??= NativeFileCopy.GetVolumeFeatures;
        var roots = new Dictionary<string, CopyRoot>(StringComparer.OrdinalIgnoreCase);
        var features = new Dictionary<string, CopyVolumeFeatures?>(StringComparer.OrdinalIgnoreCase);
        FileOperationCopyItem[] items = request.GetCopyItems().ToArray();
        string[] destinations = items.Select(static item => item.Destination).Append(request.Destination)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        foreach (string path in items.Select(static item => item.Source).Concat(destinations))
        {
            string normalized = NormalizePath(path);
            string root = RootOf(normalized);
            if (roots.ContainsKey(root)) continue;
            CopyStorageKind kind;
            string comparableRoot = root;
            if (root.StartsWith(@"\\", StringComparison.Ordinal))
                kind = IsSupportedShare(root) ? CopyStorageKind.Network : CopyStorageKind.Unsupported;
            else
            {
                DriveType drive = getDriveType(root);
                kind = drive switch
                {
                    DriveType.Fixed => CopyStorageKind.Local,
                    DriveType.Network => CopyStorageKind.Network,
                    _ => CopyStorageKind.Unsupported,
                };
                if (kind == CopyStorageKind.Network)
                {
                    string? mapped = getMappedRoot(root);
                    if (mapped is null || !IsSupportedShare(mapped)) kind = CopyStorageKind.Unsupported;
                    else comparableRoot = EnsureTrailingSeparator(NormalizePath(mapped));
                }
            }
            CopyVolumeFeatures? volume = null;
            string volumeRoot = RootOf(comparableRoot);
            if (kind != CopyStorageKind.Unsupported && !features.TryGetValue(volumeRoot, out volume))
            {
                volume = getVolumeFeatures(volumeRoot);
                features.Add(volumeRoot, volume);
            }
            roots.Add(root, new(comparableRoot, kind, volume));
        }
        string[] sources = items.Select(static item => item.Source)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        return new(roots, sources, destinations);
    }

    internal bool SourceSupportsNamedStreams(string path) => GetRoot(path).Features?.SupportsNamedStreams == true;
    internal bool ContainsPath(string path) => _roots.ContainsKey(RootOf(NormalizePath(path)));

    internal bool MustCheckStreams(string path, bool directory) => CanFastCopy
        && (directory || !DestinationSupportsNamedStreams) && SourceSupportsNamedStreams(path);

    internal string GetComparisonPath(string path)
    {
        string normalized = NormalizePath(path);
        string root = RootOf(normalized);
        string remainder = normalized.Length > root.Length ? normalized[root.Length..] : string.Empty;
        return Path.TrimEndingDirectorySeparator(Path.Combine(_roots[root].ComparableRoot, remainder));
    }

    internal static bool IsSupportedShare(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        string normalized = NormalizePath(path);
        if (!normalized.StartsWith(@"\\", StringComparison.Ordinal)
            || normalized.StartsWith(@"\\.\", StringComparison.Ordinal)
            || normalized.StartsWith(@"\\?\", StringComparison.Ordinal)
            || WslCopyPolicy.IsWslDestination(normalized)) return false;
        ReadOnlySpan<char> share = normalized.AsSpan(2).TrimEnd('\\');
        int separator = share.IndexOf('\\');
        return separator > 0 && separator < share.Length - 1;
    }

    private CopyRoot GetRoot(string path) => _roots[RootOf(NormalizePath(path))];

    private static string NormalizePath(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (!Path.IsPathFullyQualified(path)) throw new ArgumentException("A fully qualified copy path is required.", nameof(path));
        if (path.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase)) path = @"\\" + path[8..];
        else if (path.StartsWith(@"\\?\", StringComparison.Ordinal) && path.Length > 6 && path[5] == ':') path = path[4..];
        return Path.GetFullPath(path);
    }

    private static string RootOf(string normalized) => EnsureTrailingSeparator(Path.GetPathRoot(normalized)!);
    private static string EnsureTrailingSeparator(string path) =>
        Path.EndsInDirectorySeparator(path) ? path : path + Path.DirectorySeparatorChar;

    private static string? ReadMappedRoot(string root)
    {
        var remote = new StringBuilder(1024);
        int length = remote.Capacity;
        int result = WNetGetConnectionW(root[..2], remote, ref length);
        if (result == 234) // ERROR_MORE_DATA
        {
            remote.EnsureCapacity(length);
            result = WNetGetConnectionW(root[..2], remote, ref length);
        }
        return result == 0 ? remote.ToString() : null;
    }

    private sealed record CopyRoot(string ComparableRoot, CopyStorageKind Kind, CopyVolumeFeatures? Features);

    [DllImport("mpr.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int WNetGetConnectionW(string localName, StringBuilder remoteName, ref int length);
}
