namespace MultiExplorer.Tests;

public sealed class CopyPathProfileTests
{
    [Theory]
    [InlineData(false, false, false, false)]
    [InlineData(false, false, true, false)]
    [InlineData(false, true, false, false)]
    [InlineData(false, true, true, false)]
    [InlineData(true, false, false, true)]
    [InlineData(true, false, true, true)]
    [InlineData(true, true, false, false)]
    [InlineData(true, true, true, true)]
    public void StreamPolicy_PreservesRequiredChecksForFilesAndDirectories(
        bool sourceStreams, bool destinationStreams, bool directory, bool expected)
    {
        var request = Request([@"C:\source"], @"D:\destination");
        CopyPathProfile profile = CopyPathProfile.Create(request, static _ => DriveType.Fixed,
            getVolumeFeatures: root => new CopyVolumeFeatures(root.StartsWith("C", StringComparison.Ordinal)
                ? sourceStreams : destinationStreams));
        Assert.True(profile.CanFastCopy);
        Assert.Equal(expected, profile.MustCheckStreams(@"C:\source\child", directory));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void OpticalDrivesUseTheStandardShellCopyPath(bool opticalDestination)
    {
        var request = opticalDestination ? Request([@"C:\source"], @"R:\target")
            : Request([@"R:\source"], @"C:\target");
        CopyPathProfile profile = CopyPathProfile.Create(request,
            root => root.StartsWith('R') ? DriveType.CDRom : DriveType.Fixed,
            getVolumeFeatures: _ => new(true));
        Assert.False(profile.CanFastCopy);
        Assert.False(profile.UsesNetwork);
    }

    [Theory]
    [InlineData(@"\\server\share\folder", true)]
    [InlineData(@"\\?\UNC\server\share\folder", true)]
    [InlineData(@"\\server\share", true)]
    [InlineData(@"\\server", false)]
    [InlineData(@"\\wsl$\Ubuntu\folder", false)]
    [InlineData(@"\\?\UNC\wsl.localhost\Ubuntu\folder", false)]
    [InlineData(@"\\.\C:\folder", false)]
    public void ShareClassification_OnlyAcceptsFilesystemShares(string path, bool expected) =>
        Assert.Equal(expected, CopyPathProfile.IsSupportedShare(path));

    [Fact]
    public void MappedAndExtendedPaths_CompareToTheSameShareSubdirectory()
    {
        var request = Request([@"Z:\folder"], @"\\server\share\base\target");
        int queries = 0;
        CopyPathProfile profile = CopyPathProfile.Create(request, _ => DriveType.Network,
            _ => @"\\server\share\base", root =>
            {
                queries++;
                Assert.Equal(@"\\server\share\", root);
                return new(true);
            });
        Assert.True(profile.CanFastCopy);
        Assert.True(profile.UsesNetwork);
        Assert.Equal(1, queries);
        Assert.Equal(@"\\server\share\base\folder", profile.GetComparisonPath(@"Z:\folder"));
        Assert.Equal(profile.GetComparisonPath(@"Z:\folder"),
            profile.GetComparisonPath(@"\\?\UNC\server\share\base\folder"));
    }

    [Fact]
    public void MappedWslAndUnknownCapabilities_KeepTheShellPath()
    {
        var request = Request([@"Z:\source"], @"C:\target");
        CopyPathProfile mappedWsl = CopyPathProfile.Create(request,
            root => root.StartsWith('Z') ? DriveType.Network : DriveType.Fixed,
            _ => @"\\wsl.localhost\Ubuntu", _ => new(true));
        Assert.False(mappedWsl.CanFastCopy);
        CopyPathProfile unknown = CopyPathProfile.Create(request,
            root => root.StartsWith('Z') ? DriveType.Network : DriveType.Fixed,
            _ => @"\\server\share", _ => null);
        Assert.False(unknown.CanFastCopy);
    }

    [Fact]
    public void StreamChecks_RespectBothFilesystemsAndRetainDirectoryStreams()
    {
        CopyPathProfile nasSource = CopyPathProfile.Create(Request([@"\\nas\share\source"], @"C:\target"),
            _ => DriveType.Fixed, getVolumeFeatures: root => new(!root.StartsWith(@"\\", StringComparison.Ordinal)));
        Assert.True(nasSource.CanFastCopy);
        Assert.False(nasSource.MustCheckStreams(@"\\nas\share\source\folder", directory: true));
        CopyPathProfile nasDestination = CopyPathProfile.Create(Request([@"C:\source"], @"\\nas\share\target"),
            _ => DriveType.Fixed, getVolumeFeatures: root => new(!root.StartsWith(@"\\", StringComparison.Ordinal)));
        Assert.True(nasDestination.CanFastCopy);
        Assert.True(nasDestination.MustCheckStreams(@"C:\source\file.txt", directory: false));
        Assert.True(nasDestination.MustCheckStreams(@"C:\source\folder", directory: true));
        CopyPathProfile streamsAtBothEnds = CopyPathProfile.Create(Request([@"C:\source"], @"\\nas\share\target"),
            _ => DriveType.Fixed, getVolumeFeatures: _ => new(true));
        Assert.False(streamsAtBothEnds.MustCheckStreams(@"C:\source\file.txt", directory: false));
        Assert.True(streamsAtBothEnds.MustCheckStreams(@"C:\source\folder", directory: true));
    }

    [Fact]
    public void ReadOnlySourcesAreSupportedButReadOnlyDestinationsStayOnShell()
    {
        var request = Request([@"\\nas\readonly\source"], @"C:\target");
        Assert.True(CopyPathProfile.Create(request, _ => DriveType.Fixed,
            getVolumeFeatures: root => new(false, root.StartsWith(@"\\", StringComparison.Ordinal))).CanFastCopy);
        request.Destination = @"\\nas\readonly\target";
        Assert.False(CopyPathProfile.Create(request, _ => DriveType.Fixed,
            getVolumeFeatures: _ => new(false, true)).CanFastCopy);
    }

    [Theory]
    [InlineData(true, true, true)]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(false, false, false)]
    public void HigherConcurrencyRequiresConfirmedSolidStateStorageAtBothEnds(
        bool sourceSolidState, bool destinationSolidState, bool expected)
    {
        var request = Request([@"C:\first", @"C:\second"], @"D:\destination");
        var queries = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        CopyPathProfile profile = CopyPathProfile.Create(request, static _ => DriveType.Fixed,
            getVolumeFeatures: root =>
            {
                queries[root] = queries.GetValueOrDefault(root) + 1;
                return new(true, IsSolidState: root.StartsWith('C') ? sourceSolidState : destinationSolidState);
            });
        Assert.Equal(expected, profile.UsesOnlySolidStateStorage);
        Assert.True(profile.CanFastCopy);
        Assert.Equal(2, queries.Count);
        Assert.All(queries.Values, count => Assert.Equal(1, count));
    }

    [Theory]
    [InlineData(@"\\server\share\source", @"C:\target")]
    [InlineData(@"C:\source", @"\\server\share\target")]
    [InlineData(@"Z:\source", @"C:\target")]
    public void NetworkPathsNeverOptIntoLocalSolidStateLimits(string source, string destination)
    {
        CopyPathProfile profile = CopyPathProfile.Create(Request([source], destination),
            root => root.StartsWith('Z') ? DriveType.Network : DriveType.Fixed,
            getMappedRoot: _ => @"\\server\share",
            getVolumeFeatures: _ => new(true, IsSolidState: true));
        Assert.True(profile.CanFastCopy);
        Assert.True(profile.UsesNetwork);
        Assert.False(profile.UsesOnlySolidStateStorage);
    }

    [Theory]
    [InlineData(false, true, true, 128, 32768, 16, 4)]
    [InlineData(false, true, true, 128, 524288, 16, 4)]
    [InlineData(false, true, true, 128, 524289, 16, 1)]
    [InlineData(false, true, true, 127, 32768, 16, 1)]
    [InlineData(false, true, true, 128, 32768, 1, 1)]
    [InlineData(false, true, true, 128, 32768, 2, 2)]
    [InlineData(false, true, true, 128, 32768, 3, 3)]
    [InlineData(false, true, true, 128, 32768, 64, 4)]
    [InlineData(false, true, false, 128, 32768, 16, 2)]
    [InlineData(false, true, false, 128, 32768, 1, 1)]
    [InlineData(false, true, true, 8, 33554432, 16, 1)]
    [InlineData(false, true, true, 0, 0, 16, 1)]
    [InlineData(true, false, true, 128, 32768, 16, 4)]
    [InlineData(true, false, false, 128, 32768, 16, 4)]
    [InlineData(false, false, true, 128, 32768, 16, 4)]
    [InlineData(false, false, false, 128, 32768, 16, 4)]
    public void WorkerLimitsRespectMediaCpuWorkloadAndLargeFileCap(bool network, bool sameVolume,
        bool solidState, int count, int bytesPerItem, int cpu, int expected)
    {
        CopyTransferLimits limits = CopyTransferLimits.Create(network, sameVolume, count,
            (ulong)count * (ulong)bytesPerItem, cpu, solidState);
        Assert.Equal(expected, limits.FileWorkers);
        Assert.Equal(1, limits.LargeFiles);
    }

    [Theory]
    [InlineData(@"\\server\share\")]
    [InlineData(@"\\?\UNC\server\share\")]
    [InlineData(@"\\.\PhysicalDrive0")]
    [InlineData(@"C:\not-a-volume-root")]
    [InlineData(@"C:")]
    public void StorageDeviceProbeRejectsNonLocalVolumeRootsWithoutAccessingThem(string path) =>
        Assert.False(NativeFileCopy.IsSolidStateVolume(path));

    private static FileOperationRequest Request(string[] sources, string destination) => new()
    {
        Sources = sources, Destination = destination, Kind = FileOperationKind.Copy, UseFastLocalCopy = true,
    };
}
