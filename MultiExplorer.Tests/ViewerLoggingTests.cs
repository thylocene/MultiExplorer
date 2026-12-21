using System.Diagnostics;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;

namespace MultiExplorer.Tests;

public sealed class ViewerLoggingTests
{
    [Theory]
    [InlineData(true)] [InlineData(false)]
    public async Task UnavailableLogDoesNotPreventRendererStartupOrCleanExit(bool locked)
    {
        string root = Directory.CreateTempSubdirectory("MultiExplorer.ViewerLog.Tests.").FullName;
        Process? process = null;
        try
        {
            string pipeName = "MultiExplorer.ReviewLog." + Guid.NewGuid().ToString("N");
            using var pipe = new NamedPipeServerStream(pipeName, PipeDirection.InOut, 1,
                PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            string log = locked ? Path.Combine(root, "locked.log") : Path.Combine(root, "missing", "renderer.log");
            using FileStream? held = locked ? new(log, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None) : null;
            var start = new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "BuiltInViewer", "MultiExplorer.ViewerHost.exe"))
            { UseShellExecute = false, CreateNoWindow = true };
            foreach (string argument in new[] { "--pipe", pipeName, "--state", Path.Combine(root, "state"), "--log", log })
                start.ArgumentList.Add(argument);
            process = Process.Start(start)!;
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            await pipe.WaitForConnectionAsync(timeout.Token);
            using var reader = new StreamReader(pipe, Encoding.UTF8, false, 4096, leaveOpen: true);
            using var writer = new StreamWriter(pipe, new UTF8Encoding(false), 4096, leaveOpen: true) { AutoFlush = true };
            string ready = (await reader.ReadLineAsync(timeout.Token))!;
            using JsonDocument message = JsonDocument.Parse(ready);
            Assert.Equal("Ready", message.RootElement.GetProperty("Type").GetString());
            await writer.WriteLineAsync("{\"Type\":\"Close\",\"RequestId\":1}".AsMemory(), timeout.Token);
            await process.WaitForExitAsync(timeout.Token);
            Assert.Equal(0, process.ExitCode);
        }
        finally
        {
            if (process is { HasExited: false })
            { process.Kill(entireProcessTree: true); await process.WaitForExitAsync(); }
            process?.Dispose();
            Directory.Delete(root, recursive: true);
        }
    }
}

