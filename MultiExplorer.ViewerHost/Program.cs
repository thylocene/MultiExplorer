// GPL-3.0-or-later. Uses the bundled QuickLook engine; see LICENSE-GPL.txt.
using System.Reflection;
using System.Runtime.CompilerServices;
using QuickLook.Common.Helpers;

namespace MultiExplorer.ViewerHost;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        var options = new Dictionary<string, string>(StringComparer.Ordinal);
        for (int index = 0; index + 1 < args.Length; index += 2) options[args[index]] = args[index + 1];
        if (!options.TryGetValue("--pipe", out string? pipe)
            || !options.TryGetValue("--state", out string? state)
            || !options.TryGetValue("--log", out string? log)) return;
        try
        {
            Directory.CreateDirectory(state);
            Trace(log, "Initializing renderer settings.");
            AppDomain.CurrentDomain.AssemblyResolve += ResolveRendererAssembly;
            RuntimeHelpers.RunClassConstructor(typeof(SettingHelper).TypeHandle);
            typeof(SettingHelper).GetField("LocalDataPath", BindingFlags.Public | BindingFlags.Static)!.SetValue(null, state);
            SettingHelper.Set("AllowDarkTheme", true, "QuickLook.Plugin.TextViewer");
            Run(pipe, log);
        }
        catch (Exception ex) { Trace(log, ex.ToString()); Environment.ExitCode = 1; }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Run(string pipe, string log)
    {
        Trace(log, "Creating renderer application.");
        var app = new RendererApplication(pipe, log);
        Trace(log, "Loading renderer resources.");
        app.InitializeRendererResources();
        Trace(log, "Starting renderer dispatcher.");
        app.Run();
    }

    internal static void Trace(string log, string message)
    {
        try { File.AppendAllText(log, $"{DateTimeOffset.Now:O} {message}{Environment.NewLine}"); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
            or System.Security.SecurityException or ArgumentException or NotSupportedException)
        {
            System.Diagnostics.Debug.WriteLine($"Renderer logging unavailable: {ex.Message}");
        }
    }

    private static Assembly? ResolveRendererAssembly(object? sender, ResolveEventArgs args)
    {
        string? name = new AssemblyName(args.Name).Name;
        if (name is null || name.EndsWith(".resources", StringComparison.Ordinal)) return null;
        string local = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, name + ".dll");
        if (File.Exists(local)) return Assembly.LoadFrom(local);
        string? file = Directory.EnumerateFiles(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "QuickLook.Plugin"), name + ".dll", SearchOption.AllDirectories)
            .OrderBy(path => path.Length).FirstOrDefault();
        return file is null ? null : Assembly.LoadFrom(file);
    }
}
