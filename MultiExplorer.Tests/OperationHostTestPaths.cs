namespace MultiExplorer.Tests;

internal static class OperationHostTestPaths
{
    internal static string Executable
    {
        get
        {
            // Release adds a runtime directory below the target framework.
            // Run the helper with its own runtime files: the test runner's
            // dependencies may include incompatible versions of those files.
            DirectoryInfo configuration = new(AppContext.BaseDirectory);
            while (configuration.Parent is { } parent
                && !parent.Name.Equals("bin", StringComparison.OrdinalIgnoreCase))
                configuration = parent;

            DirectoryInfo repository = configuration.Parent?.Parent?.Parent
                ?? throw new DirectoryNotFoundException("The test repository directory was not found.");
            string path = Path.Combine(repository.FullName, "MultiExplorer.OperationHost", "bin",
                configuration.Name, "net10.0-windows", "win-x64", "MultiExplorer.OperationHost.exe");
            if (!File.Exists(path))
                throw new FileNotFoundException("The built operation host was not found.", path);
            return path;
        }
    }
}
