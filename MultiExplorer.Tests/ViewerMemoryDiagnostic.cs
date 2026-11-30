using System.ComponentModel;
using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;

namespace MultiExplorer.Tests;

/// <summary>Runs real-renderer memory sampling in an isolated, opt-in diagnostic child.</summary>
internal static class ViewerMemoryDiagnostic
{
    internal static async Task RunAsync(string root)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        Directory.CreateDirectory(root);
        string text = Path.Combine(root, "sample.txt");
        await File.WriteAllLinesAsync(text, Enumerable.Range(0, 1000).Select(index => $"Line {index}: viewer memory measurement with local test content."));
        string image = Path.Combine(root, "3840x2160.png");
        using (var bitmap = new Bitmap(3840, 2160))
        {
            using Graphics graphics = Graphics.FromImage(bitmap);
            using var brush = new LinearGradientBrush(new Rectangle(0, 0, bitmap.Width, bitmap.Height),
                Color.CornflowerBlue, Color.OrangeRed, 45f);
            graphics.FillRectangle(brush, 0, 0, bitmap.Width, bitmap.Height);
            bitmap.Save(image, ImageFormat.Png);
        }
        string document = Path.Combine(root, "sample.docx");
        await OfficePreviewFixtures.WriteAsync(document, "docx");
        using var owner = new Form { ShowInTaskbar = false, StartPosition = FormStartPosition.Manual,
            Location = new Point(-30000, -30000), AutoScaleDimensions = new SizeF(96, 96), AutoScaleMode = AutoScaleMode.Dpi };
        owner.Show();
        var samples = new List<MemorySample>();
        foreach (string path in new[] { text, image, document })
        {
            string scenario = Path.GetFileName(path);
            await using var office = new OfficeDocumentRenderer(Path.Combine(AppContext.BaseDirectory, "BuiltInViewer", "OfficeRenderer"));
            var sessions = new List<BundledFileViewerSession>();
            await using (var manager = new BuiltInFileViewerManager(() => true, () =>
            {
                var session = new BundledFileViewerSession(offscreen: true, officeRenderer: office);
                sessions.Add(session);
                return session;
            }))
            {
                await manager.PrepareAsync();
                await SampleAsync("warm");
                for (int count = 1; count <= 3; count++)
                {
                    await manager.ToggleAsync(owner, path);
                    await UntilAsync(() => sessions.All(session => session.PreviewWindow is { IsLoading: false }));
                    await SampleAsync(count + " windows");
                }
                sessions[1].PreviewWindow!.Close();
                sessions[2].PreviewWindow!.Close();
                await UntilAsync(() => sessions.Skip(1).All(session => session.ProcessId is null
                    && !Directory.Exists(session.StateDirectory)));
                await SampleAsync("extras closed");
                sessions[0].PreviewWindow!.Close();
                await UntilAsync(() => sessions[0].PreviewWindow is null);
                await SampleAsync("all windows closed; first renderer warm");
            }
            Assert.All(sessions, session => Assert.Null(session.ProcessId));

            async Task SampleAsync(string stage)
            {
                // Sample after asynchronous plugin loading and initial layout have settled.
                await Task.Delay(1500);
                int[] renderers = ProcessTree(sessions.Select(session => session.ProcessId).OfType<int>().ToArray());
                int[] officeProcesses = ProcessTree(new[] { office.ProcessId, office.EngineProcessId }.OfType<int>().ToArray());
                samples.Add(new(scenario, stage, renderers, officeProcesses, Measure(renderers), Measure(officeProcesses),
                    Measure([Environment.ProcessId]), office.ConversionCount, office.CacheHitCount));
                await File.WriteAllTextAsync(Path.Combine(root, "memory.json"), JsonSerializer.Serialize(samples,
                    new JsonSerializerOptions { WriteIndented = true }));
            }
        }
        await File.WriteAllTextAsync(Path.Combine(root, "completed.txt"), "All viewer sessions and shared Office engines disposed.");
    }

    private static int[] ProcessTree(int[] roots)
    {
        using SafeFileHandle snapshot = CreateToolhelp32Snapshot(2, 0);
        if (snapshot.IsInvalid) throw new Win32Exception(Marshal.GetLastWin32Error());
        var entry = new ProcessEntry { Size = (uint)Marshal.SizeOf<ProcessEntry>() };
        if (!Process32First(snapshot, ref entry)) throw new Win32Exception(Marshal.GetLastWin32Error());
        var parents = new Dictionary<int, int>();
        do { parents[(int)entry.ProcessId] = (int)entry.ParentProcessId; }
        while (Process32Next(snapshot, ref entry));
        var included = roots.ToHashSet();
        bool changed;
        do
        {
            changed = false;
            foreach ((int processId, int parent) in parents)
                if (included.Contains(parent)) changed |= included.Add(processId);
        } while (changed);
        return [.. included.Order()];
    }

    private static ProcessMemory Measure(int[] processIds)
    {
        long privateBytes = 0, workingSet = 0;
        foreach (int processId in processIds)
        {
            using Process process = Process.GetProcessById(processId);
            process.Refresh();
            privateBytes += process.PrivateMemorySize64;
            workingSet += process.WorkingSet64;
        }
        return new(privateBytes, workingSet);
    }

    private static async Task UntilAsync(Func<bool> condition)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        while (!condition()) await Task.Delay(30, timeout.Token);
    }

    private sealed record ProcessMemory(long PrivateBytes, long WorkingSetBytes);
    private sealed record MemorySample(string File, string Stage, int[] RendererProcessIds, int[] SharedOfficeProcessIds,
        ProcessMemory Renderers, ProcessMemory SharedOfficeEngine, ProcessMemory DiagnosticHost,
        int OfficeConversions, int OfficeCacheHits);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ProcessEntry
    {
        public uint Size, Usage, ProcessId;
        public nuint DefaultHeap;
        public uint Module, Threads, ParentProcessId;
        public int Priority;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string Executable;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern SafeFileHandle CreateToolhelp32Snapshot(uint flags, uint processId);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Process32First(SafeFileHandle snapshot, ref ProcessEntry entry);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Process32Next(SafeFileHandle snapshot, ref ProcessEntry entry);
}
