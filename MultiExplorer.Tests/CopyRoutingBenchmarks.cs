extern alias OperationHost;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Loader;
using System.Security.Cryptography;
using System.Text.Json;
using Host = OperationHost::MultiExplorer;

namespace MultiExplorer.Tests;

[Collection("OperationManager")]
public sealed class CopyRoutingBenchmarks(Xunit.Abstractions.ITestOutputHelper output)
{
    [OptionalFact("MULTIEXPLORER_COPY_ROUTING_BENCHMARK=1", "MULTIEXPLORER_COPY_BASELINE_ASSEMBLY", "MULTIEXPLORER_COPY_BENCHMARK_REPORT")]
    [Trait("Category", "Performance")]
    public async Task CompareSavedHelperWithCurrentRoutingAndScheduling()
    {
        string baselinePath = OptionalTestEnvironment.Require("MULTIEXPLORER_COPY_BASELINE_ASSEMBLY");
        string report = OptionalTestEnvironment.Require("MULTIEXPLORER_COPY_BENCHMARK_REPORT");
        string temporary = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath()));
        Assert.StartsWith(temporary + Path.DirectorySeparatorChar, Path.GetFullPath(baselinePath), StringComparison.OrdinalIgnoreCase);
        Assert.StartsWith(temporary + Path.DirectorySeparatorChar, Path.GetFullPath(report), StringComparison.OrdinalIgnoreCase);
        string root = Directory.CreateTempSubdirectory("MultiExplorer.CopyRoutingBenchmark.").FullName;
        string? previousStore = Environment.GetEnvironmentVariable(FileOperationStore.DirectoryOverrideEnvironmentVariable);
        var context = new AssemblyLoadContext("SavedCopyHelper", isCollectible: true);
        var baseline = new Engine("Before", context.LoadFromAssemblyPath(baselinePath));
        var candidate = new Engine("After", typeof(Host.FastFileOperation).Assembly);
        var samples = new List<object>();
        try
        {
            Environment.SetEnvironmentVariable(FileOperationStore.DirectoryOverrideEnvironmentVariable, Path.Combine(root, "operations"));
            Directory.CreateDirectory(report);
            foreach (string workload in new[] { "SmallFiles", "MixedWithCompressedFile", "LargeFilesAheadOfSmallFiles" })
            {
                string source = Directory.CreateDirectory(Path.Combine(root, workload)).FullName;
                await Task.Run(() =>
                {
                    byte[] block = new byte[1024 * 1024];
                    new Random(42).NextBytes(block);
                    // Create large files first to exercise the shared-queue wait.
                    if (workload == "LargeFilesAheadOfSmallFiles")
                        for (int index = 0; index < 20; index++)
                        {
                            using var stream = File.Create(Path.Combine(source, $"large-{index:D2}.bin"));
                            for (int part = 0; part < 33; part++) stream.Write(block);
                        }
                    for (int index = 0; index < 1024; index++)
                        File.WriteAllBytes(Path.Combine(source, $"small-{index:D4}.bin"), block.AsSpan(0, 8192).ToArray());
                });
                if (workload == "MixedWithCompressedFile")
                    await NtfsCompressionTests.CompressAsync(Path.Combine(source, "small-0000.bin"));
                string[] files = Directory.GetFiles(source);
                var expected = new Dictionary<string, (byte[] Hash, DateTime Modified)>();
                foreach (string file in files)
                {
                    await using FileStream stream = File.OpenRead(file);
                    expected[Path.GetFileName(file)] = (await SHA256.HashDataAsync(stream), File.GetLastWriteTimeUtc(file));
                }
                for (int round = 0; round < 4; round++)
                {
                    Engine[] order = round % 2 == 0 ? [baseline, candidate] : [candidate, baseline];
                    foreach (Engine engine in order)
                    {
                        string destination = Directory.CreateDirectory(Path.Combine(root, $"{workload}-{round}-{engine.Name}")).FullName;
                        var measurement = await engine.CopyAsync(source, destination);
                        string target = Path.Combine(destination, workload);
                        Assert.Equal(files.Length, Directory.GetFiles(target).Length);
                        foreach ((string name, var entry) in expected)
                        {
                            await using FileStream stream = File.OpenRead(Path.Combine(target, name));
                            Assert.Equal(entry.Hash, await SHA256.HashDataAsync(stream));
                            Assert.Equal(entry.Modified, File.GetLastWriteTimeUtc(Path.Combine(target, name)));
                        }
                        Assert.Equal("Completed", measurement.Status);
                        output.WriteLine($"{workload}, {engine.Name}, round {round}: {measurement.Total:F1} ms; preparation {measurement.Scan:F1} ms; fast={measurement.Fast}; verified {files.Length} payloads.");
                        if (round > 0)
                            samples.Add(new { Workload = workload, Engine = engine.Name, Round = round,
                                Files = files.Length, measurement.Total, measurement.Scan, measurement.Fast });
                        Directory.Delete(destination, recursive: true);
                        await File.WriteAllTextAsync(Path.Combine(report, "copy-routing-benchmark.json"), JsonSerializer.Serialize(new
                        {
                            Baseline = baseline.Assembly.GetName().Version?.ToString(),
                            Candidate = candidate.Assembly.GetName().Version?.ToString(),
                            Runtime = Environment.Version.ToString(), Processors = Environment.ProcessorCount,
                            Scope = "Synthetic local same-volume workloads, warm caches, one warm-up and three alternating-order measured rounds. Includes preflight, transfer, metadata and progress persistence; excludes fixture creation and hash/timestamp verification. No explicit durability flush, cold-cache, sustained-throughput or network claim.",
                            Samples = samples,
                        }, new JsonSerializerOptions { WriteIndented = true }));
                    }
                }
                Directory.Delete(source, recursive: true);
            }
        }
        finally
        {
            Environment.SetEnvironmentVariable(FileOperationStore.DirectoryOverrideEnvironmentVariable, previousStore);
            context.Unload();
            Assert.Equal(temporary, Path.GetDirectoryName(Path.GetFullPath(root)), ignoreCase: true);
            Directory.Delete(root, recursive: true);
        }
    }

    private sealed class Engine(string name, Assembly assembly)
    {
        internal string Name => name;
        internal Assembly Assembly => assembly;
        private Type Find(string name) => assembly.GetType("MultiExplorer." + name, throwOnError: true)!;
        private static readonly BindingFlags HiddenStatic = BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public;

        internal async Task<(double Total, double Scan, bool Fast, string Status)> CopyAsync(string source, string destination)
        {
            Type requestType = Find("FileOperationRequest");
            object request = Activator.CreateInstance(requestType)!;
            void Set(string property, object value) => requestType.GetProperty(property)!.SetValue(request, value);
            Set("Id", Guid.NewGuid()); Set("Kind", Enum.Parse(Find("FileOperationKind"), "Copy"));
            Set("Sources", new[] { source }); Set("Destination", destination);
            Set("UseFastLocalCopy", true); Set("CreatedUtc", DateTime.UtcNow);
            Type progressType = typeof(Action<>).MakeGenericType(Find("CopyScanProgress"));
            Delegate progress = typeof(CopyRoutingBenchmarks).GetMethod(nameof(Ignore), BindingFlags.Static | BindingFlags.NonPublic)!
                .MakeGenericMethod(Find("CopyScanProgress")).CreateDelegate(progressType);
            var watch = Stopwatch.StartNew();
            object plan = (await AwaitResultAsync((Task)Find("CopyPreflight").GetMethod("ScanAsync", HiddenStatic)!
                .Invoke(null, [request, progress, CancellationToken.None])!))!;
            double scan = watch.Elapsed.TotalMilliseconds;
            bool fast = (bool)Find("FastFileOperation").GetMethod("CanExecute", HiddenStatic)!.Invoke(null, [request, plan])!;
            object choice = Enum.Parse(Find("CopyConflictChoice"), "Ask");
            object state;
            if (fast)
            {
                state = Activator.CreateInstance(Find("FileOperationState"))!;
                state.GetType().GetProperty("Id")!.SetValue(state, requestType.GetProperty("Id")!.GetValue(request));
                MethodInfo copy = Find("FastFileOperation").GetMethod("CopyAsync", HiddenStatic)!;
                await (Task)Invoke(copy, request, plan, choice, state)!;
            }
            else state = await RunOnStaAsync(() => Invoke(Find("ShellFileOperation").GetMethod("Execute", HiddenStatic)!,
                request, false, IntPtr.Zero, plan, choice)!);
            return (watch.Elapsed.TotalMilliseconds, scan, fast,
                state.GetType().GetProperty("Status")!.GetValue(state)!.ToString()!);
        }

        private static object? Invoke(MethodInfo method, params object?[] supplied)
        {
            object?[] arguments = method.GetParameters().Select(static parameter =>
                parameter.ParameterType == typeof(IntPtr) && parameter.DefaultValue is int handle
                    ? (object)new IntPtr(handle) : parameter.DefaultValue).ToArray();
            Array.Copy(supplied, arguments, supplied.Length);
            return method.Invoke(null, arguments);
        }

        private static async Task<object?> AwaitResultAsync(Task task)
        {
            await task.ConfigureAwait(false);
            return task.GetType().GetProperty("Result")!.GetValue(task);
        }

        private static Task<object> RunOnStaAsync(Func<object> action)
        {
            var completion = new TaskCompletionSource<object>(TaskCreationOptions.RunContinuationsAsynchronously);
            var thread = new Thread(() =>
            {
                int initialized = OleInitialize(IntPtr.Zero);
                try { Marshal.ThrowExceptionForHR(initialized); completion.TrySetResult(action()); }
                catch (Exception ex) { completion.TrySetException(ex); }
                finally { if (initialized >= 0) OleUninitialize(); }
            }) { IsBackground = true };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            return completion.Task;
        }
    }

    private static void Ignore<T>(T value) { }
    [DllImport("ole32.dll")] private static extern int OleInitialize(IntPtr reserved);
    [DllImport("ole32.dll")] private static extern void OleUninitialize();
}
