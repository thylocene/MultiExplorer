using System.IO.Pipes;
using System.Reflection;
using System.Text;
using System.Text.Json;

namespace MultiExplorer.Tests;

/// <summary>Private child process; VSTest loads this assembly normally.</summary>
internal static class ViewerTestHost
{
    [STAThread]
    public static void Main(string[] args)
    {
        if (args.Contains("--main-window-test", StringComparer.Ordinal)) { RunMainWindowTest(args); return; }
        if (args.Contains("--exit-test", StringComparer.Ordinal)) { RunExitTest(args); return; }
        using var context = new ApplicationContext();
        using var dispatcher = new Control();
        _ = dispatcher.Handle;
        dispatcher.BeginInvoke(async () =>
        {
            try { await RunPipeAsync(args); }
            catch (Exception ex) { Console.Error.WriteLine(ex); Environment.ExitCode = 1; }
            finally { context.ExitThread(); }
        });
        Application.Run(context);
    }

    private static void RunMainWindowTest(string[] args)
    {
        string root = args[Array.IndexOf(args, "--main-window-test") + 1];
        void Record(string stage) => File.AppendAllText(Path.Combine(root, "progress.log"), $"{DateTimeOffset.Now:O} {stage}{Environment.NewLine}");
        Record("Starting main-window child");
        string folder = Path.Combine(root, "files");
        bool direct3D = bool.Parse(args[Array.IndexOf(args, "--direct3d") + 1]);
        Environment.SetEnvironmentVariable(FileOperationStore.DirectoryOverrideEnvironmentVariable, Path.Combine(root, "operations"));
        Record("Initializing WinForms");
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        ThemeManager.SetCurrent(ApplicationTheme.Dark);
        var settings = new AppSettings
        {
            FileViewer = "BuiltIn", LeftPanelPath = folder, RightPanelPath = folder,
            MinimizeToTray = false, WindowWidth = 900, WindowHeight = 600,
            UseDirect3DRendering = direct3D, ApplicationTheme = "Dark",
        };
        using var main = new MainForm(settings, false, folder,
            synchronizeStartupRegistration: () => Task.CompletedTask, saveSettings: _ => { });
        Record("Main form constructed");
        main.StartPosition = FormStartPosition.Manual;
        main.Location = new Point(-30000, -30000);
        main.ShowInTaskbar = false;
        const BindingFlags fields = BindingFlags.Instance | BindingFlags.NonPublic;
        var panel = (PanelView)typeof(MainForm).GetField("_leftPanel", fields)!.GetValue(main)!;
        var coordinator = (ViewerShutdownCoordinator)typeof(MainForm).GetField("_viewerShutdown", fields)!.GetValue(main)!;
        FieldInfo controllerField = typeof(PanelView).GetField("_filePreviewController", fields)!;
        ((FilePreviewController)controllerField.GetValue(panel)!).Dispose();
        var viewer = new BundledFileViewerSession(stateDirectory: Path.Combine(root, "state"), offscreen: true);
        controllerField.SetValue(panel, new FilePreviewController(builtInViewer: viewer, viewerShutdown: coordinator));
        bool opened = false;
        var closeTimer = new System.Diagnostics.Stopwatch();
        main.Shown += async (_, _) =>
        {
            try
            {
                Record("Main form shown; waiting for file list");
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
                var list = (ManagedDetailsListView)typeof(PanelView).GetField("_managedDetailsListView", fields)!.GetValue(panel)!;
                while (!list.HasLoadedDirectory(folder)) await Task.Delay(30, timeout.Token);
                Record("File list ready");
                list.SelectAllItems();
                string path = Path.Combine(folder, "main-window-preview.md");
                if (list.SelectedPath != path) throw new InvalidOperationException("The preview fixture was not selected.");
                var space = new KeyEventArgs(Keys.Space);
                typeof(ManagedDetailsListView).GetMethod("OnKeyDown", fields | BindingFlags.DeclaredOnly)!.Invoke(list, [list, space]);
                while (viewer.CurrentPreview is null) await Task.Delay(50, timeout.Token);
                opened = space.SuppressKeyPress && viewer.CurrentPreview.Renderer?.Contains("MarkdownViewer", StringComparison.Ordinal) == true;
                BuiltInFileViewerForm preview = viewer.PreviewWindow!;
                Message escape = Message.Create(preview.PreviewHandle, 0x100, (nint)Keys.Escape, 0);
                if (!preview.PreFilterMessage(ref escape)) throw new InvalidOperationException("Esc did not close the preview.");
                while (viewer.PreviewWindow is not null || viewer.CurrentPreview is not null)
                    await Task.Delay(20, timeout.Token);
                Record("Preview opened and closed; exiting");
                closeTimer.Start();
                main.Close();
            }
            catch (Exception ex)
            {
                await File.WriteAllTextAsync(Path.Combine(root, "failure.txt"), ex.ToString());
                Environment.ExitCode = 1;
                main.Dispose();
            }
        };
        using var context = new ViewerApplicationContext(main, async () =>
        {
            Record("Application context completing cleanup");
            await main.ShutdownFileViewersAsync();
            await viewer.DisposeAsync();
            closeTimer.Stop();
            var office = (OfficeDocumentRenderer)typeof(MainForm).GetField("_officeRenderer", fields)!.GetValue(main)!;
            await File.WriteAllTextAsync(Path.Combine(root, "completed.json"), JsonSerializer.Serialize(new
            {
                Opened = opened, CloseSeconds = closeTimer.Elapsed.TotalSeconds, main.BrowserShutdownTimedOut,
                ViewerStopped = viewer.ProcessId is null, OfficeStopped = office.ProcessId is null,
            }));
        });
        Application.Run(context);
    }

    private static async Task RunPipeAsync(string[] args)
    {
        string state = args[Array.IndexOf(args, "--state") + 1];
        string pipeName = args[Array.IndexOf(args, "--pipe") + 1];
        string mode = File.ReadAllText(Path.Combine(state, "mode.txt"));
        string launches = Path.Combine(state, "launches.txt");
        int launch = File.Exists(launches) ? int.Parse(File.ReadAllText(launches)) + 1 : 1;
        File.WriteAllText(launches, launch.ToString());
        using var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
        await pipe.ConnectAsync(15000);
        using var writer = new StreamWriter(pipe, new UTF8Encoding(false), 4096, true) { AutoFlush = true };
        using var reader = new StreamReader(pipe, Encoding.UTF8, true, 4096, true);
        await writer.WriteLineAsync("{\"Type\":\"Ready\",\"Plugins\":[]}");
        bool formatError = false;
        while (await reader.ReadLineAsync() is { } line)
        {
            using var request = JsonDocument.Parse(line);
            string? type = request.RootElement.GetProperty("Type").GetString();
            int id = request.RootElement.GetProperty("RequestId").GetInt32();
            if (type == "Clear" && launch == 1)
            {
                await File.WriteAllTextAsync(Path.Combine(state, "entered.txt"), mode);
                if (mode == "hang") { await Task.Delay(Timeout.Infinite); break; }
                if (mode == "malformed") { await writer.WriteLineAsync("{invalid-json"); continue; }
                if (mode == "disconnect") { pipe.Dispose(); await Task.Delay(Timeout.Infinite); break; }
            }
            if (type == "Close") break;
            if (type == "Open" && mode == "format-error" && !formatError)
            {
                formatError = true;
                await writer.WriteLineAsync(JsonSerializer.Serialize(new { Type = "Error", RequestId = id, Error = "Unsupported test format" }));
                continue;
            }
            await writer.WriteLineAsync(JsonSerializer.Serialize(new
            {
                Type = type == "Open" ? "Opened" : "Cleared", RequestId = id,
            }));
        }
    }

    private static void RunExitTest(string[] args)
    {
        string root = args[Array.IndexOf(args, "--exit-test") + 1];
        var office = new OfficeDocumentRenderer(args[Array.IndexOf(args, "--engine") + 1]);
        OfficeDocumentPreview? preview = null;
        string? workspace = null;
        string? previewRoot = null;
        using var form = new Form { ShowInTaskbar = false, StartPosition = FormStartPosition.Manual,
            Location = new Point(-30000, -30000), AutoScaleDimensions = new SizeF(96, 96), AutoScaleMode = AutoScaleMode.Dpi };
        form.Shown += async (_, _) =>
        {
            try
            {
                preview = await office.RenderAsync(Path.Combine(root, "source.docx"));
                workspace = (string?)typeof(OfficeDocumentRenderer).GetField("_workspace", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(office);
                previewRoot = Directory.GetParent(Path.GetDirectoryName(preview.Path)!)!.FullName;
                await File.WriteAllTextAsync(Path.Combine(root, "started.json"), JsonSerializer.Serialize(new { workspace, previewRoot }));
            }
            catch (Exception ex) { Console.Error.WriteLine(ex); Environment.ExitCode = 1; }
            finally { form.Close(); }
        };
        using var context = new ViewerApplicationContext(form, async () =>
        {
            await Task.Delay(100);
            if (preview is not null) await preview.DisposeAsync();
            await office.DisposeAsync();
            await File.WriteAllTextAsync(Path.Combine(root, "completed.json"), JsonSerializer.Serialize(new
            {
                WorkspaceDeleted = workspace is not null && !Directory.Exists(workspace),
                PreviewDeleted = previewRoot is not null && !Directory.Exists(previewRoot),
            }));
        });
        Application.Run(context);
    }
}

