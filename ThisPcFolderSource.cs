using System.Runtime.InteropServices;

namespace MultiExplorer;

/// <summary>Reads Windows' actual This PC folder, without probing drive readiness.</summary>
internal sealed class ThisPcFolderSource : IBreadcrumbFolderSource
{
    internal const string RootPath = "shell:MyComputerFolder";
    private static readonly SemaphoreSlim ScanSlots = new(2);

    public async Task LoadAsync(string path, IProgress<BreadcrumbFolderBatch> progress,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(progress);
        await ScanSlots.WaitAsync(cancellationToken).ConfigureAwait(false);
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                ReadFolders(progress, cancellationToken);
                completion.TrySetResult();
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                completion.TrySetCanceled(cancellationToken);
            }
            catch (Exception ex)
            {
                completion.TrySetException(new IOException("Could not read the folders in This PC.", ex));
            }
            finally { ScanSlots.Release(); }
        }) { IsBackground = true, Name = "MultiExplorer.ThisPC" };
        try
        {
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
        }
        catch
        {
            ScanSlots.Release();
            throw;
        }
        await completion.Task.ConfigureAwait(false);
    }

    private static void ReadFolders(IProgress<BreadcrumbFolderBatch> progress, CancellationToken cancellationToken)
    {
        dynamic? shell = null;
        dynamic? folder = null;
        dynamic? items = null;
        var folders = new List<BreadcrumbFolder>();
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            Type shellType = Type.GetTypeFromCLSID(new Guid("13709620-C279-11CE-A49E-444553540000"), throwOnError: true)!;
            shell = Activator.CreateInstance(shellType)
                ?? throw new IOException("Windows Shell automation is unavailable.");
            folder = shell.NameSpace(17)
                ?? throw new IOException("The This PC folder is unavailable.");
            items = folder.Items();
            int count = items.Count;
            for (int index = 0; index < count; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                dynamic? item = items.Item(index);
                try
                {
                    if (item is null || !(bool)item.IsFolder) continue;
                    string name = item.Name;
                    string target = item.Path;
                    string? linkTarget = NetworkShortcutNavigation.TryGetTarget(target,
                        Environment.GetFolderPath(Environment.SpecialFolder.NetworkShortcuts,
                            Environment.SpecialFolderOption.DoNotVerify));
                    if (!(bool)item.IsFileSystem && linkTarget is null) continue;
                    target = linkTarget ?? target;
                    if (string.IsNullOrWhiteSpace(name) || !Path.IsPathFullyQualified(target)) continue;
                    folders.Add(new(name, target));
                    cancellationToken.ThrowIfCancellationRequested();
                    progress.Report(new(folders.OrderBy(value => value.Name, StringComparer.CurrentCultureIgnoreCase).ToArray()));
                }
                finally { Release(item); }
            }
        }
        finally
        {
            Release(items);
            Release(folder);
            Release(shell);
        }
        cancellationToken.ThrowIfCancellationRequested();
        progress.Report(new(folders.OrderBy(value => value.Name, StringComparer.CurrentCultureIgnoreCase).ToArray()));
    }

    private static void Release(object? value)
    {
        if (value is not null && Marshal.IsComObject(value)) Marshal.ReleaseComObject(value);
    }
}
