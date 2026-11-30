extern alias OperationHost;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Host = OperationHost::MultiExplorer;
using Xunit.Abstractions;

namespace MultiExplorer.Tests;

[Collection("OperationManager")]
public sealed class CopyPerformanceTests(ITestOutputHelper output)
{
    [OptionalFact("MULTIEXPLORER_COPY_DIRECTORY_BENCHMARK=1")]
    [Trait("Category", "Performance")]
    public async Task FolderHeavyCopyBenchmarkAsync()
    {
        OptionalTestEnvironment.Require("MULTIEXPLORER_COPY_DIRECTORY_BENCHMARK", "1");
        string root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(),
            "MultiExplorer.FolderCopyPerformance.Tests", Guid.NewGuid().ToString("N"))).FullName;
        string? previousStore = Environment.GetEnvironmentVariable(FileOperationStore.DirectoryOverrideEnvironmentVariable);
        try
        {
            Environment.SetEnvironmentVariable(FileOperationStore.DirectoryOverrideEnvironmentVariable, Path.Combine(root, "operations"));
            string source = Directory.CreateDirectory(Path.Combine(root, "source")).FullName;
            byte[] data = new byte[2048];
            new Random(42).NextBytes(data);
            for (int index = 0; index < 1500; index++)
            {
                string directory = Directory.CreateDirectory(Path.Combine(source,
                    $"branch-{index / 60:D2}", $"folder-{index:D4}")).FullName;
                Directory.CreateDirectory(Path.Combine(directory, "empty"));
                await File.WriteAllBytesAsync(Path.Combine(directory, "file.bin"), data);
            }
            string destination = Directory.CreateDirectory(Path.Combine(root, "destination")).FullName;
            var request = new Host.FileOperationRequest
            {
                Id = Guid.NewGuid(), Kind = Host.FileOperationKind.Copy, UseFastLocalCopy = true,
                Sources = [source], Destination = destination, CreatedUtc = DateTime.UtcNow,
            };
            Host.CopyPlan plan = await Host.CopyPreflight.ScanAsync(request, _ => { }, default);
            var state = new Host.FileOperationState { Id = request.Id, Kind = request.Kind };
            double? allBytesPublishedAt = null;
            var watch = Stopwatch.StartNew();
            await Host.FastFileOperation.CopyAsync(request, plan, Host.CopyConflictChoice.Ask, state,
                publishState: snapshot =>
                {
                    if (snapshot.BytesCompleted == snapshot.TotalBytes)
                        allBytesPublishedAt ??= watch.Elapsed.TotalMilliseconds;
                });
            double total = watch.Elapsed.TotalMilliseconds;
            Assert.Equal(Host.FileOperationStatus.Completed, state.Status);
            Assert.Equal(plan.Metrics.ItemCount, state.CompletedItems);
            output.WriteLine($"1,500 files in 3,026 folders: {total:F1} ms total; "
                + $"{total - (allBytesPublishedAt ?? total):F1} ms after all bytes were reported copied.");
        }
        finally
        {
            Environment.SetEnvironmentVariable(FileOperationStore.DirectoryOverrideEnvironmentVariable, previousStore);
            Directory.Delete(root, true);
        }
    }

    [OptionalFact("MULTIEXPLORER_COPY_BENCHMARK=1")]
    [Trait("Category", "Performance")]
    public async Task LocalCopyBenchmarkAsync()
    {
        // Opt in: timing depends on the disk, cache and antivirus. Keep this out
        // of routine test runs and never enforce a machine-dependent threshold.
        OptionalTestEnvironment.Require("MULTIEXPLORER_COPY_BENCHMARK", "1");
        bool fast = Environment.GetEnvironmentVariable("MULTIEXPLORER_COPY_ENGINE") == "fast";
        output.WriteLine(fast ? "Fast local copy engine" : "Windows Shell copy engine");
        string root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(),
            "MultiExplorer.CopyPerformance.Tests", Guid.NewGuid().ToString("N"))).FullName;
        string? previousStore = Environment.GetEnvironmentVariable(FileOperationStore.DirectoryOverrideEnvironmentVariable);
        try
        {
            Environment.SetEnvironmentVariable(FileOperationStore.DirectoryOverrideEnvironmentVariable,
                Path.Combine(root, "operations"));
            byte[] data = new byte[1024 * 1024];
            new Random(42).NextBytes(data);
            string small = Directory.CreateDirectory(Path.Combine(root, "small")).FullName;
            for (int index = 0; index < 1_000; index++)
                await File.WriteAllBytesAsync(Path.Combine(small, $"{index:D4}.bin"), data.AsMemory(0, 32 * 1024).ToArray());
            string large = Path.Combine(root, "large.bin");
            await using (var stream = new FileStream(large, FileMode.CreateNew, FileAccess.Write,
                FileShare.None, 1024 * 1024, FileOptions.Asynchronous))
            {
                for (int index = 0; index < 256; index++) await stream.WriteAsync(data);
            }
            foreach (string source in new[] { small, large })
            {
                for (int run = 0; run < 3; run++)
                {
                    string destination = Directory.CreateDirectory(Path.Combine(root,
                        $"{Path.GetFileName(source)}-{run}")).FullName;
                    var request = new Host.FileOperationRequest
                    {
                        Id = Guid.NewGuid(), Kind = Host.FileOperationKind.Copy,
                        UseFastLocalCopy = fast,
                        Sources = [source], Destination = destination, CreatedUtc = DateTime.UtcNow,
                    };
                    var watch = Stopwatch.StartNew();
                    Host.CopyPlan plan = await Host.CopyPreflight.ScanAsync(request, _ => { }, default);
                    double scanMilliseconds = watch.Elapsed.TotalMilliseconds;
                    Host.FileOperationState state;
                    if (fast)
                    {
                        Assert.True(Host.FastFileOperation.CanExecute(request, plan));
                        state = new Host.FileOperationState { Id = request.Id, Kind = request.Kind };
                        await Host.FastFileOperation.CopyAsync(request, plan, Host.CopyConflictChoice.Ask, state);
                    }
                    else state = await ExecuteAsync(request, plan);
                    double totalMilliseconds = watch.Elapsed.TotalMilliseconds;
                    Assert.True(state.Status == Host.FileOperationStatus.Completed,
                        $"{state.Status}: {state.FailureStage}: {state.Error}");
                    Assert.Equal(plan.Metrics.ItemCount, state.CompletedItems);
                    output.WriteLine($"{Path.GetFileName(source)} run {run + 1}: scan {scanMilliseconds:F1} ms; "
                        + $"transfer {totalMilliseconds - scanMilliseconds:F1} ms; total {totalMilliseconds:F1} ms");
                }
            }
        }
        finally
        {
            Environment.SetEnvironmentVariable(FileOperationStore.DirectoryOverrideEnvironmentVariable, previousStore);
            Directory.Delete(root, true);
        }
    }

    [OptionalFact("MULTIEXPLORER_COMPRESSED_COPY_BENCHMARK=1", "MULTIEXPLORER_COPY_BENCHMARK_REPORT")]
    [Trait("Category", "Performance")]
    public async Task CompressedDestinationBenchmarkAsync()
    {
        OptionalTestEnvironment.Require("MULTIEXPLORER_COMPRESSED_COPY_BENCHMARK", "1");
        string reportDirectory = Environment.GetEnvironmentVariable("MULTIEXPLORER_COPY_BENCHMARK_REPORT")
            ?? throw new InvalidOperationException("A local temporary report directory is required.");
        string temporary = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath()));
        Assert.StartsWith(temporary + Path.DirectorySeparatorChar, Path.GetFullPath(reportDirectory), StringComparison.OrdinalIgnoreCase);
        Directory.CreateDirectory(reportDirectory);
        string root = Directory.CreateTempSubdirectory("MultiExplorer.CompressedCopyBenchmark.").FullName;
        string? previousStore = Environment.GetEnvironmentVariable(FileOperationStore.DirectoryOverrideEnvironmentVariable);
        var measurements = new List<object>();
        try
        {
            Environment.SetEnvironmentVariable(FileOperationStore.DirectoryOverrideEnvironmentVariable, Path.Combine(root, "operations"));
            string input = Directory.CreateDirectory(Path.Combine(root, "input")).FullName;
            string source = Directory.CreateDirectory(Path.Combine(input, "payload")).FullName;
            var random = new Random(42);
            byte[] data = new byte[1024 * 1024];
            random.NextBytes(data);
            for (int index = 0; index < 1200; index++)
            {
                string folder = Directory.CreateDirectory(Path.Combine(source, $"group-{index / 20:D3}")).FullName;
                await File.WriteAllBytesAsync(Path.Combine(folder, $"file-{index:D4}.bin"), data.AsMemory(0, 8192).ToArray());
            }
            for (int index = 0; index < 6; index++)
            {
                random.NextBytes(data);
                await using var stream = new FileStream(Path.Combine(source, $"large-{index}.bin"), FileMode.CreateNew,
                    FileAccess.Write, FileShare.None, data.Length, FileOptions.Asynchronous);
                for (int part = 0; part < (index < 4 ? 8 : 40); part++) await stream.WriteAsync(data);
            }
            string[] sourceFiles = Directory.GetFiles(source, "*", SearchOption.AllDirectories);
            var hashes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (string file in sourceFiles)
            {
                await using FileStream stream = File.OpenRead(file);
                hashes[Path.GetRelativePath(input, file)] = Convert.ToHexString(await System.Security.Cryptography.SHA256.HashDataAsync(stream));
            }
            long bytes = sourceFiles.Sum(file => new FileInfo(file).Length);
            string manifest = Path.Combine(root, "fixture-manifest.txt");
            await File.WriteAllLinesAsync(manifest, sourceFiles);
            DirectoryInfo? repository = new(AppContext.BaseDirectory);
            while (repository is not null && !File.Exists(Path.Combine(repository.FullName, "Copy-ReleaseSource.ps1"))) repository = repository.Parent;
            Assert.NotNull(repository);
            string copyScript = Path.Combine(repository.FullName, "Copy-ReleaseSource.ps1");
            string wrapper = Path.Combine(root, "Run-ScriptBenchmark.ps1");
            await File.WriteAllTextAsync(wrapper, """
                param($CopyScript, $SourceRoot, $Manifest, $Destination, $Report)
                $ErrorActionPreference='Stop'
                $ProgressPreference='SilentlyContinue'
                $watch=[Diagnostics.Stopwatch]::StartNew()
                $result=& $CopyScript -SourceRoot $SourceRoot -ManifestPath $Manifest -Destination $Destination -ThrottleLimit 8 -Verbose:$false
                $watch.Stop()
                [pscustomobject]@{TotalMilliseconds=$watch.Elapsed.TotalMilliseconds;CopyMilliseconds=$result.Elapsed.TotalMilliseconds;Files=$result.FilesCopied;Workers=$result.CopyWorkers;PowerShellVersion=$PSVersionTable.PSVersion.ToString()} | ConvertTo-Json | Set-Content -LiteralPath $Report -Encoding UTF8
                """);
            string powershell = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "PowerShell", "7", "pwsh.exe");
            if (!File.Exists(powershell)) powershell = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
            string[] engines = ["Windows", "PowerShell8", "Fast"];
            for (int run = 0; run < 3; run++)
            {
                for (int position = 0; position < engines.Length; position++)
                {
                    string engine = engines[(position + run) % engines.Length];
                    string destination = Directory.CreateDirectory(Path.Combine(root, $"{run}-{engine}")).FullName;
                    await NtfsCompressionTests.CompressAsync(destination);
                    double elapsed;
                    string? powershellVersion = null;
                    if (engine == "PowerShell8")
                    {
                        string report = Path.Combine(root, $"script-{run}.json");
                        var start = new ProcessStartInfo(powershell)
                        {
                            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
                        };
                        foreach (string argument in new[] { "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", wrapper,
                            "-CopyScript", copyScript, "-SourceRoot", input, "-Manifest", manifest,
                            "-Destination", destination, "-Report", report }) start.ArgumentList.Add(argument);
                        using var process = new Process { StartInfo = start };
                        Assert.True(process.Start());
                        Task<string> stdout = process.StandardOutput.ReadToEndAsync();
                        Task<string> stderr = process.StandardError.ReadToEndAsync();
                        await process.WaitForExitAsync();
                        Assert.True(process.ExitCode == 0, (await stdout) + (await stderr));
                        using var scriptResult = System.Text.Json.JsonDocument.Parse(await File.ReadAllTextAsync(report));
                        elapsed = scriptResult.RootElement.GetProperty("TotalMilliseconds").GetDouble();
                        powershellVersion = scriptResult.RootElement.GetProperty("PowerShellVersion").GetString();
                        Assert.Equal(sourceFiles.Length, scriptResult.RootElement.GetProperty("Files").GetInt32());
                        Assert.Equal(8, scriptResult.RootElement.GetProperty("Workers").GetInt32());
                    }
                    else
                    {
                        var request = new Host.FileOperationRequest
                        {
                            Id = Guid.NewGuid(), Kind = Host.FileOperationKind.Copy, Sources = [source],
                            Destination = destination, UseFastLocalCopy = true, CreatedUtc = DateTime.UtcNow,
                        };
                        var watch = Stopwatch.StartNew();
                        Host.CopyPlan plan = await Host.CopyPreflight.ScanAsync(request, _ => { }, default);
                        Assert.True(Host.FastFileOperation.CanExecute(request, plan));
                        Host.FileOperationState state;
                        if (engine == "Fast")
                        {
                            state = new Host.FileOperationState { Id = request.Id, Kind = request.Kind };
                            await Host.FastFileOperation.CopyAsync(request, plan, Host.CopyConflictChoice.Ask, state);
                        }
                        else state = await ExecuteAsync(request, plan);
                        elapsed = watch.Elapsed.TotalMilliseconds;
                        Assert.True(state.Status == Host.FileOperationStatus.Completed, $"{state.Status}: {state.Error}");
                        Assert.Equal(plan.Metrics.ItemCount, state.CompletedItems);
                    }
                    Assert.Equal(sourceFiles.Length, Directory.GetFiles(destination, "*", SearchOption.AllDirectories).Length);
                    foreach ((string relative, string hash) in hashes)
                    {
                        string target = Path.Combine(destination, relative);
                        await using FileStream stream = File.OpenRead(target);
                        Assert.Equal(hash, Convert.ToHexString(await System.Security.Cryptography.SHA256.HashDataAsync(stream)));
                        Assert.Equal(File.GetLastWriteTimeUtc(Path.Combine(input, relative)), File.GetLastWriteTimeUtc(target));
                        Assert.True(File.GetAttributes(target).HasFlag(FileAttributes.Compressed), target);
                    }
                    measurements.Add(new { Engine = engine, Run = run + 1, Milliseconds = elapsed, PowerShellVersion = powershellVersion });
                    output.WriteLine($"{engine} run {run + 1}: {elapsed:F1} ms; {sourceFiles.Length} files, {bytes} bytes; hashes/times/compression verified.");
                    var result = new
                    {
                        FileCount = sourceFiles.Length, Bytes = bytes, ProcessorCount = Environment.ProcessorCount,
                        SameDrive = true, CompressedDestination = true, IdenticalPayload = true,
                        Note = "Warm cache; rotating engine order and fresh destinations. Includes preflight/script setup, excludes process startup and post-copy verification. No explicit durability flush. Script uses eight workers; application uses its normal limits. Synthetic local fixture, not the user's backup.",
                        Measurements = measurements,
                    };
                    await File.WriteAllTextAsync(Path.Combine(reportDirectory, "compressed-copy-benchmark.json"),
                        System.Text.Json.JsonSerializer.Serialize(result, new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
                }
            }
        }
        finally
        {
            Environment.SetEnvironmentVariable(FileOperationStore.DirectoryOverrideEnvironmentVariable, previousStore);
            if (!string.Equals(Path.GetDirectoryName(Path.GetFullPath(root)), temporary, StringComparison.OrdinalIgnoreCase))
                throw new IOException("Refusing to remove an unexpected benchmark directory.");
            Directory.Delete(root, recursive: true);
        }
    }

    private static Task<Host.FileOperationState> ExecuteAsync(Host.FileOperationRequest request, Host.CopyPlan plan)
    {
        var completion = new TaskCompletionSource<Host.FileOperationState>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            int result = OleInitialize(IntPtr.Zero);
            try
            {
                Marshal.ThrowExceptionForHR(result);
                completion.SetResult(Host.ShellFileOperation.Execute(request,
                    showNativeProgressDialog: false, copyPlan: plan));
            }
            catch (Exception ex) { completion.SetException(ex); }
            finally { if (result >= 0) OleUninitialize(); }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return completion.Task;
    }

    [DllImport("ole32.dll")] private static extern int OleInitialize(IntPtr reserved);
    [DllImport("ole32.dll")] private static extern void OleUninitialize();
}
