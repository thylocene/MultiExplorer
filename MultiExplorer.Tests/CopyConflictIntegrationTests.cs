using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace MultiExplorer.Tests;

[Collection("OperationManager")]
public sealed class CopyConflictIntegrationTests
{
    [Theory]
    [InlineData(false, "Replace existing files")]
    [InlineData(true, "Replace existing files")]
    [InlineData(false, "Skip existing files")]
    [InlineData(true, "Skip existing files")]
    [InlineData(false, "Let me decide for each file")]
    [InlineData(true, "Let me decide for each file")]
    [InlineData(false, "Cancel copy")]
    [InlineData(true, "Cancel copy")]
    public async Task Broker_CopyBatchUsesOneConflictDecisionAcrossFoldersAsync(bool fast, string choice)
    {
        string root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(),
            "MultiExplorer.SyncBatch.Tests", Guid.NewGuid().ToString("N"))).FullName;
        string? previousStore = Environment.GetEnvironmentVariable(FileOperationStore.DirectoryOverrideEnvironmentVariable);
        Process? process = null;
        try
        {
            var items = new List<FileOperationCopyItem>();
            var targets = new List<string>();
            for (int index = 0; index < 3; index++)
            {
                // Include both directions and identical names in separate folders.
                string source = Directory.CreateDirectory(Path.Combine(root,
                    index % 2 == 0 ? "left" : "right", $"folder-{index}")).FullName;
                string destination = Directory.CreateDirectory(Path.Combine(root,
                    index % 2 == 0 ? "right" : "left", $"folder-{index}")).FullName;
                string existing = Path.Combine(destination, "same.txt");
                await File.WriteAllTextAsync(existing, "original");
                await File.WriteAllTextAsync(Path.Combine(source, "same.txt"), $"replacement {index}");
                if (fast && index == 0)
                    await NtfsCompressionTests.CompressAsync(Path.Combine(source, "same.txt"));
                await File.WriteAllTextAsync(Path.Combine(source, "new.txt"), $"new {index}");
                targets.Add(existing);
                items.Add(new(Path.Combine(source, "same.txt"), destination));
                items.Add(new(Path.Combine(source, "new.txt"), destination));
            }
            Environment.SetEnvironmentVariable(FileOperationStore.DirectoryOverrideEnvironmentVariable, Path.Combine(root, "operations"));
            Guid id = Guid.NewGuid();
            FileOperationStore.WriteRequest(new()
            {
                Id = id, Kind = FileOperationKind.Copy, Sources = items.Select(item => item.Source).ToArray(),
                Destination = items[0].Destination, CopyItems = items.ToArray(), UseFastLocalCopy = fast,
                CreatedUtc = DateTime.UtcNow, Theme = ApplicationTheme.Dark,
            });
            process = Process.Start(new ProcessStartInfo
            {
                FileName = Path.Combine(AppContext.BaseDirectory, "MultiExplorer.OperationHost.exe"),
                UseShellExecute = false, ArgumentList = { "--broker", "--exit-when-idle" },
            });
            Assert.NotNull(process);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(35));
            IntPtr decision = await FindButtonAsync(process.Id, choice, timeout.Token);
            FileOperationState waiting = FileOperationStore.TryReadState(FileOperationStore.StatePath(id))!;
            Assert.Equal(3, waiting.Conflicts);
            Assert.Equal("multiple locations", waiting.DestinationDisplayName);
            foreach (string target in targets)
            {
                Assert.Equal("original", await File.ReadAllTextAsync(target));
                Assert.False(File.Exists(Path.Combine(Path.GetDirectoryName(target)!, "new.txt")));
            }
            NativeMethods.PostMessage(decision, 0x00F5, IntPtr.Zero, IntPtr.Zero);
            if (choice == "Let me decide for each file")
            {
                IntPtr replace = await FindButtonAsync(process.Id, "Files being copied", timeout.Token);
                NativeMethods.PostMessage(replace, 0x00F5, IntPtr.Zero, IntPtr.Zero);
                NativeMethods.PostMessage(await FindButtonAsync(process.Id, "Continue", timeout.Token),
                    0x00F5, IntPtr.Zero, IntPtr.Zero);
            }
            // A second replacement question would keep the broker running here.
            await process.WaitForExitAsync(timeout.Token);
            FileOperationState state = FileOperationStore.TryReadState(FileOperationStore.StatePath(id))!;
            Assert.Equal(choice == "Cancel copy" ? FileOperationStatus.Cancelled : FileOperationStatus.Completed, state.Status);
            Assert.Equal(fast && choice != "Cancel copy", state.UsedFastCopy);
            for (int index = 0; index < targets.Count; index++)
            {
                bool replace = choice is "Replace existing files" or "Let me decide for each file";
                Assert.Equal(replace ? $"replacement {index}" : "original", await File.ReadAllTextAsync(targets[index]));
                Assert.Equal(choice != "Cancel copy", File.Exists(Path.Combine(Path.GetDirectoryName(targets[index])!, "new.txt")));
            }
        }
        finally
        {
            if (process is { HasExited: false })
            {
                process.Kill(entireProcessTree: true);
                await process.WaitForExitAsync();
            }
            process?.Dispose();
            Environment.SetEnvironmentVariable(FileOperationStore.DirectoryOverrideEnvironmentVariable, previousStore);
            Directory.Delete(root, true);
        }
    }

    [Theory]
    [InlineData("Replace")]
    [InlineData("Keep both")]
    [InlineData("Skip matching")]
    [InlineData("No selection")]
    [InlineData("Cancel")]
    [InlineData("Request cancellation")]
    public async Task Broker_PerFileReviewHonoursSelectionOrCancellationBeforeCopyAsync(string choice)
    {
        string root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(),
            "MultiExplorer.CopyReview.Tests", Guid.NewGuid().ToString("N"))).FullName;
        string? previousStore = Environment.GetEnvironmentVariable(FileOperationStore.DirectoryOverrideEnvironmentVariable);
        Process? process = null;
        try
        {
            string source = Directory.CreateDirectory(Path.Combine(root, "source")).FullName;
            string destination = Directory.CreateDirectory(Path.Combine(root, "destination")).FullName;
            await File.WriteAllTextAsync(Path.Combine(source, "different.txt"), "replacement");
            await File.WriteAllTextAsync(Path.Combine(destination, "different.txt"), "original");
            await File.WriteAllTextAsync(Path.Combine(source, "same.txt"), "identical");
            File.Copy(Path.Combine(source, "same.txt"), Path.Combine(destination, "same.txt"));
            await File.WriteAllTextAsync(Path.Combine(source, "new.txt"), "new file");
            Environment.SetEnvironmentVariable(FileOperationStore.DirectoryOverrideEnvironmentVariable, Path.Combine(root, "operations"));
            Guid id = Guid.NewGuid();
            FileOperationStore.WriteRequest(new()
            {
                Id = id, Kind = FileOperationKind.Copy, Sources = Directory.GetFiles(source),
                UseFastLocalCopy = true,
                Destination = destination, CreatedUtc = DateTime.UtcNow, Theme = ApplicationTheme.Dark,
            });
            process = Process.Start(new ProcessStartInfo
            {
                FileName = Path.Combine(AppContext.BaseDirectory, "MultiExplorer.OperationHost.exe"),
                UseShellExecute = false, ArgumentList = { "--broker", "--exit-when-idle" },
            });
            Assert.NotNull(process);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            IntPtr review = await FindButtonAsync(process.Id, "Let me decide for each file", timeout.Token);
            AssertWindowTheme(review, ApplicationTheme.Dark);
            NativeMethods.PostMessage(review, 0x00F5, IntPtr.Zero, IntPtr.Zero);
            IntPtr next = await FindButtonAsync(process.Id, "Continue", timeout.Token);
            AssertWindowTheme(next, ApplicationTheme.Dark);
            await Task.Delay(1_300, timeout.Token);
            Assert.True(NativeMethods.IsWindowVisible(next));
            AssertChoiceIsAboveProgress(process.Id, next);
            Assert.False(File.Exists(Path.Combine(destination, "new.txt")));
            Assert.Equal("original", await File.ReadAllTextAsync(Path.Combine(destination, "different.txt")));
            if (choice is "Replace" or "Keep both" or "Skip matching")
                NativeMethods.PostMessage(await FindButtonAsync(process.Id, "Files being copied", timeout.Token), 0x00F5, IntPtr.Zero, IntPtr.Zero);
            if (choice == "Keep both")
                NativeMethods.PostMessage(await FindButtonAsync(process.Id, "Files already in the destination", timeout.Token), 0x00F5, IntPtr.Zero, IntPtr.Zero);
            if (choice == "Skip matching")
                NativeMethods.PostMessage(await FindButtonAsync(process.Id, "Skip 1 files with the same date and size", timeout.Token), 0x00F5, IntPtr.Zero, IntPtr.Zero);
            if (choice == "Request cancellation") FileOperationStore.RequestCancellation(id);
            else NativeMethods.PostMessage(choice == "Cancel"
                ? await FindButtonAsync(process.Id, "Cancel", timeout.Token) : next, 0x00F5, IntPtr.Zero, IntPtr.Zero);
            await process.WaitForExitAsync(timeout.Token);
            FileOperationState? state = FileOperationStore.TryReadState(FileOperationStore.StatePath(id));
            Assert.NotNull(state);
            bool cancelled = choice is "Cancel" or "Request cancellation";
            Assert.Equal(cancelled ? FileOperationStatus.Cancelled : FileOperationStatus.Completed, state.Status);
            Assert.Equal(!cancelled, state.UsedFastCopy);
            Assert.Equal(CopyConflictChoice.ChoosePerFile, state.ConflictChoice);
            Assert.Equal(!cancelled, File.Exists(Path.Combine(destination, "new.txt")));
            Assert.Equal(choice is "Replace" or "Skip matching" ? "replacement" : "original",
                await File.ReadAllTextAsync(Path.Combine(destination, "different.txt")));
            Assert.True((choice == "Keep both") == File.Exists(Path.Combine(destination, "different (2).txt")),
                $"{choice}: {string.Join(", ", Directory.GetFiles(destination).Select(Path.GetFileName))}");
            Assert.Equal(choice == "Keep both", File.Exists(Path.Combine(destination, "same (2).txt")));
            if (!cancelled) Assert.Equal(choice switch
            {
                "No selection" => 1, "Skip matching" => 2, _ => 3,
            }, state.TotalItems);
            Assert.Equal("identical", await File.ReadAllTextAsync(Path.Combine(destination, "same.txt")));
        }
        finally
        {
            if (process is { HasExited: false })
            {
                process.Kill(entireProcessTree: true);
                await process.WaitForExitAsync();
            }
            process?.Dispose();
            Environment.SetEnvironmentVariable(FileOperationStore.DirectoryOverrideEnvironmentVariable, previousStore);
            Directory.Delete(root, true);
        }
    }

    [Theory]
    [InlineData(2)]
    [InlineData(48)]
    public async Task Broker_RepeatedCopiesAskAgainIncludingIdenticalFilesAsync(int fileCount)
    {
        string root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(),
            "MultiExplorer.CopyConflict.Tests", Guid.NewGuid().ToString("N"))).FullName;
        string? previousStore = Environment.GetEnvironmentVariable(FileOperationStore.DirectoryOverrideEnvironmentVariable);
        Process? process = null;
        try
        {
            string source = Directory.CreateDirectory(Path.Combine(root, "source")).FullName;
            string target = Directory.CreateDirectory(Path.Combine(root, "target")).FullName;
            Directory.CreateDirectory(Path.Combine(source, "nested"));
            Directory.CreateDirectory(Path.Combine(target, "nested"));
            for (int index = 0; index < fileCount; index++)
            {
                await File.WriteAllTextAsync(Path.Combine(source, $"{index}.txt"), "identical contents");
                await File.WriteAllTextAsync(Path.Combine(target, $"{index}.txt"), "identical contents");
            }
            await File.WriteAllTextAsync(Path.Combine(source, "nested", "child.txt"), "nested contents");
            await File.WriteAllTextAsync(Path.Combine(target, "nested", "child.txt"), "nested contents");
            string[] sources = Directory.GetFileSystemEntries(source);
            Environment.SetEnvironmentVariable(FileOperationStore.DirectoryOverrideEnvironmentVariable, Path.Combine(root, "operations"));
            process = Process.Start(new ProcessStartInfo
            {
                FileName = Path.Combine(AppContext.BaseDirectory, "MultiExplorer.OperationHost.exe"),
                UseShellExecute = false, ArgumentList = { "--broker" },
            });
            Assert.NotNull(process);
            ApplicationTheme theme = ApplicationTheme.Light;
            foreach (string choice in new[] { "Replace existing files", "Cancel copy", "Skip existing files", "Replace existing files" })
            {
                theme = theme == ApplicationTheme.Light ? ApplicationTheme.Dark : ApplicationTheme.Light;
                Guid id = Guid.NewGuid();
                FileOperationStore.WriteRequest(new FileOperationRequest
                {
                    Id = id, Kind = FileOperationKind.Copy, Sources = sources, Destination = target,
                    UseFastLocalCopy = true,
                    CreatedUtc = DateTime.UtcNow, Theme = theme,
                });
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(25));
                IntPtr choiceButton = await FindButtonAsync(process!.Id, choice, timeout.Token);
                // Let the broker's delayed progress window appear while the
                // conflict dialog is open, including after a previous operation.
                await Task.Delay(1_300, timeout.Token);
                Assert.True(NativeMethods.IsWindowVisible(choiceButton));
                AssertChoiceIsAboveProgress(process.Id, choiceButton);
                AssertWindowTheme(choiceButton, theme);
                FileOperationState? waiting = FileOperationStore.TryReadState(FileOperationStore.StatePath(id));
                Assert.NotNull(waiting);
                Assert.Equal(FileOperationPhase.AwaitingDecision, waiting!.Phase);
                Assert.Equal(fileCount + 1, waiting.Conflicts);
                Assert.Equal(0, waiting.CompletedItems);
                Assert.Equal(0UL, waiting.BytesCompleted);
                Assert.Equal("identical contents", await File.ReadAllTextAsync(Path.Combine(target, "0.txt")));
                NativeMethods.PostMessage(choiceButton, 0x00F5, IntPtr.Zero, IntPtr.Zero);
                FileOperationState? finished;
                do
                {
                    await Task.Delay(25, timeout.Token);
                    finished = FileOperationStore.TryReadState(FileOperationStore.StatePath(id));
                } while (finished is not { IsTerminal: true });
                Assert.Equal(choice == "Cancel copy" ? FileOperationStatus.Cancelled : FileOperationStatus.Completed,
                    finished.Status);
                Assert.Equal(choice != "Cancel copy", finished.UsedFastCopy);
                Assert.Equal(fileCount + 1, finished.Conflicts);
                Assert.Equal(fileCount + 1, finished.ScannedFiles);
                Assert.Equal(target, finished.DestinationPath);
                Assert.Equal(choice switch
                {
                    "Replace existing files" => CopyConflictChoice.Replace,
                    "Skip existing files" => CopyConflictChoice.Skip,
                    _ => (CopyConflictChoice?)null,
                }, finished.ConflictChoice);
            }
        }
        finally
        {
            if (process is { HasExited: false })
            {
                process.Kill(entireProcessTree: true);
                await process.WaitForExitAsync();
            }
            process?.Dispose();
            Environment.SetEnvironmentVariable(FileOperationStore.DirectoryOverrideEnvironmentVariable, previousStore);
            Directory.Delete(root, recursive: true);
        }
    }

    [Theory]
    [InlineData("Replace existing files", true, true, true)]
    [InlineData("Skip existing files", false, true, true)]
    [InlineData("Cancel copy", false, false, true)]
    [InlineData("Skip existing files", false, true, false)]
    [InlineData("Request cancellation", false, false, true)]
    public async Task Broker_AsksBeforeAnyCopyAndHonoursChoiceAsync(string button, bool replace, bool copy, bool newItems)
    {
        string root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(),
            "MultiExplorer.CopyConflict.Tests", Guid.NewGuid().ToString("N"))).FullName;
        string? previousStore = Environment.GetEnvironmentVariable(FileOperationStore.DirectoryOverrideEnvironmentVariable);
        Process? process = null;
        try
        {
            string source = Directory.CreateDirectory(Path.Combine(root, "source")).FullName;
            string target = Directory.CreateDirectory(Path.Combine(root, "target")).FullName;
            string copiedFolder = Directory.CreateDirectory(Path.Combine(target, "source", "nested")).Parent!.FullName;
            Directory.CreateDirectory(Path.Combine(source, "nested"));
            if (newItems) Directory.CreateDirectory(Path.Combine(source, "new", "empty"));
            await File.WriteAllTextAsync(Path.Combine(source, "existing.txt"), "replacement");
            await File.WriteAllTextAsync(Path.Combine(source, "nested", "existing.txt"), "nested replacement");
            if (newItems)
            {
                await File.WriteAllTextAsync(Path.Combine(source, "new.txt"), "new file");
                await File.WriteAllTextAsync(Path.Combine(source, "new", "child.txt"), "new child");
            }
            await File.WriteAllTextAsync(Path.Combine(copiedFolder, "existing.txt"), "original");
            await File.WriteAllTextAsync(Path.Combine(copiedFolder, "nested", "existing.txt"), "nested original");
            Environment.SetEnvironmentVariable(FileOperationStore.DirectoryOverrideEnvironmentVariable, Path.Combine(root, "operations"));
            Guid id = Guid.NewGuid();
            FileOperationStore.WriteRequest(new FileOperationRequest
            {
                Id = id, Kind = FileOperationKind.Copy, Sources = [source], Destination = target,
                UseFastLocalCopy = true,
                CreatedUtc = DateTime.UtcNow,
            });
            process = Process.Start(new ProcessStartInfo
            {
                FileName = Path.Combine(AppContext.BaseDirectory, "MultiExplorer.OperationHost.exe"),
                UseShellExecute = false, ArgumentList = { "--broker", "--exit-when-idle" },
            });
            Assert.NotNull(process);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(25));
            IntPtr choiceButton = await FindButtonAsync(process!.Id,
                button == "Request cancellation" ? "Cancel copy" : button, timeout.Token);
            FileOperationState? waiting = FileOperationStore.TryReadState(FileOperationStore.StatePath(id));
            Assert.NotNull(waiting);
            Assert.Equal(FileOperationPhase.AwaitingDecision, waiting!.Phase);
            Assert.Equal(2, waiting.Conflicts);
            Assert.Equal(0UL, waiting.BytesCompleted);
            Assert.Equal(0, waiting.CompletedItems);
            Assert.False(File.Exists(Path.Combine(copiedFolder, "new.txt")));
            Assert.False(Directory.Exists(Path.Combine(copiedFolder, "new")));
            Assert.Equal("original", await File.ReadAllTextAsync(Path.Combine(copiedFolder, "existing.txt")));

            if (button == "Request cancellation") FileOperationStore.RequestCancellation(id);
            else NativeMethods.PostMessage(choiceButton, 0x00F5, IntPtr.Zero, IntPtr.Zero); // BM_CLICK
            await process.WaitForExitAsync(timeout.Token);
            FileOperationState? completed = FileOperationStore.TryReadState(FileOperationStore.StatePath(id));
            Assert.NotNull(completed);
            Assert.Equal(copy ? FileOperationStatus.Completed : FileOperationStatus.Cancelled, completed!.Status);
            Assert.Equal(replace ? "replacement" : "original",
                await File.ReadAllTextAsync(Path.Combine(copiedFolder, "existing.txt")));
            Assert.Equal(replace ? "nested replacement" : "nested original",
                await File.ReadAllTextAsync(Path.Combine(copiedFolder, "nested", "existing.txt")));
            Assert.Equal(copy && newItems, File.Exists(Path.Combine(copiedFolder, "new.txt")));
            Assert.Equal(copy && newItems, Directory.Exists(Path.Combine(copiedFolder, "new", "empty")));
            if (copy && newItems) Assert.Equal("new child", await File.ReadAllTextAsync(Path.Combine(copiedFolder, "new", "child.txt")));
            Assert.Equal("replacement", await File.ReadAllTextAsync(Path.Combine(source, "existing.txt")));
        }
        finally
        {
            if (process is { HasExited: false }) process.Kill(entireProcessTree: true);
            process?.Dispose();
            Environment.SetEnvironmentVariable(FileOperationStore.DirectoryOverrideEnvironmentVariable, previousStore);
            Directory.Delete(root, recursive: true);
        }
    }

    [Theory]
    [InlineData(false, "Replace")]
    [InlineData(true, "Replace")]
    [InlineData(false, "Skip")]
    [InlineData(true, "Skip")]
    [InlineData(false, "Review replace")]
    [InlineData(true, "Review replace")]
    [InlineData(false, "Keep both")]
    [InlineData(true, "Keep both")]
    [InlineData(false, "Cancel")]
    [InlineData(true, "Cancel")]
    [InlineData(false, "Request cancellation")]
    [InlineData(true, "Request cancellation")]
    [InlineData(false, "Review with arrival")]
    [InlineData(true, "Review with arrival")]
    public async Task Broker_MoveConflictsUseThemedChoicesAndPreserveSourcesAsync(bool dark, string choice)
    {
        DirectoryInfo root = Directory.CreateTempSubdirectory("MultiExplorer.MoveConflict.");
        string? previousStore = Environment.GetEnvironmentVariable(FileOperationStore.DirectoryOverrideEnvironmentVariable);
        Process? process = null;
        try
        {
            string source = root.CreateSubdirectory("source").FullName;
            string target = root.CreateSubdirectory("destination").FullName;
            string movedFolder = Directory.CreateDirectory(Path.Combine(target, "source")).FullName;
            foreach (string folder in new[] { source, movedFolder })
            {
                Directory.CreateDirectory(Path.Combine(folder, "nested"));
                Directory.CreateDirectory(Path.Combine(folder, "merged-empty"));
            }
            foreach (string relative in new[] { "existing.txt", "nested/existing.txt" })
            {
                await File.WriteAllTextAsync(Path.Combine(source, relative), "replacement " + relative);
                await File.WriteAllTextAsync(Path.Combine(movedFolder, relative), "original " + relative);
            }
            await File.WriteAllTextAsync(Path.Combine(source, "new.txt"), "new file");
            Directory.CreateDirectory(Path.Combine(source, "new", "empty"));
            await File.WriteAllTextAsync(Path.Combine(source, "new", "child.txt"), "new child");
            Environment.SetEnvironmentVariable(FileOperationStore.DirectoryOverrideEnvironmentVariable,
                Path.Combine(root.FullName, "operations"));
            Guid id = Guid.NewGuid();
            ApplicationTheme theme = dark ? ApplicationTheme.Dark : ApplicationTheme.Light;
            FileOperationStore.WriteRequest(new()
            {
                Id = id, Kind = FileOperationKind.Move, Sources = [source], Destination = target,
                UseFastLocalMove = dark, CreatedUtc = DateTime.UtcNow, Theme = theme,
            });
            process = Process.Start(new ProcessStartInfo
            {
                FileName = Path.Combine(AppContext.BaseDirectory, "MultiExplorer.OperationHost.exe"),
                UseShellExecute = false, WindowStyle = ProcessWindowStyle.Hidden,
                ArgumentList = { "--broker", "--exit-when-idle" },
            });
            Assert.NotNull(process);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(35));
            string button = choice switch
            {
                "Replace" => "Replace existing files",
                "Skip" => "Skip existing files",
                "Cancel" or "Request cancellation" => "Cancel move",
                _ => "Let me decide for each file",
            };
            IntPtr decision = await FindButtonAsync(process.Id, button, timeout.Token);
            AssertWindowTheme(decision, theme);
            FileOperationState waiting = FileOperationStore.TryReadState(FileOperationStore.StatePath(id))!;
            Assert.Equal(FileOperationPhase.AwaitingDecision, waiting.Phase);
            Assert.Equal(2, waiting.Conflicts);
            Assert.False(File.Exists(Path.Combine(movedFolder, "new.txt")));
            Assert.Equal("replacement existing.txt", await File.ReadAllTextAsync(Path.Combine(source, "existing.txt")));
            Assert.Equal("original existing.txt", await File.ReadAllTextAsync(Path.Combine(movedFolder, "existing.txt")));
            if (choice == "Request cancellation") FileOperationStore.RequestCancellation(id);
            else NativeMethods.PostMessage(decision, 0x00F5, IntPtr.Zero, IntPtr.Zero);
            if (choice is "Review replace" or "Keep both" or "Review with arrival")
            {
                IntPtr sourceHeader = await FindButtonAsync(process.Id, "Files being moved", timeout.Token);
                AssertWindowTheme(sourceHeader, theme);
                NativeMethods.PostMessage(sourceHeader, 0x00F5, IntPtr.Zero, IntPtr.Zero);
                if (choice == "Keep both")
                    NativeMethods.PostMessage(await FindButtonAsync(process.Id, "Files already in the destination", timeout.Token),
                        0x00F5, IntPtr.Zero, IntPtr.Zero);
                if (choice == "Review with arrival")
                    await File.WriteAllTextAsync(Path.Combine(source, "late.txt"), "arrived after review");
                NativeMethods.PostMessage(await FindButtonAsync(process.Id, "Continue", timeout.Token),
                    0x00F5, IntPtr.Zero, IntPtr.Zero);
            }
            await process.WaitForExitAsync(timeout.Token);
            FileOperationState state = FileOperationStore.TryReadState(FileOperationStore.StatePath(id))!;
            bool cancelled = choice is "Cancel" or "Request cancellation";
            Assert.Equal(cancelled ? FileOperationStatus.Cancelled : FileOperationStatus.Completed, state.Status);
            Assert.False(state.UsedFastMove);
            foreach (string relative in new[] { "existing.txt", "nested/existing.txt" })
            {
                bool replaced = choice is "Replace" or "Review replace" or "Review with arrival";
                Assert.Equal((replaced ? "replacement " : "original ") + relative,
                    await File.ReadAllTextAsync(Path.Combine(movedFolder, relative)));
                Assert.Equal(cancelled || choice == "Skip", File.Exists(Path.Combine(source, relative)));
                if (choice == "Keep both")
                    Assert.Equal("replacement " + relative, await File.ReadAllTextAsync(
                        Path.Combine(movedFolder, Path.GetDirectoryName(relative)!, "existing (2).txt")));
            }
            Assert.Equal(!cancelled, File.Exists(Path.Combine(movedFolder, "new.txt")));
            Assert.Equal(!cancelled, Directory.Exists(Path.Combine(movedFolder, "new", "empty")));
            Assert.Equal(cancelled || choice is "Skip" or "Review with arrival", Directory.Exists(source));
            if (!cancelled) Assert.False(Directory.Exists(Path.Combine(source, "merged-empty")));
            if (choice == "Review with arrival")
                Assert.Equal("arrived after review", await File.ReadAllTextAsync(Path.Combine(source, "late.txt")));
        }
        finally
        {
            if (process is { HasExited: false })
            {
                process.Kill(entireProcessTree: true);
                await process.WaitForExitAsync();
            }
            process?.Dispose();
            Environment.SetEnvironmentVariable(FileOperationStore.DirectoryOverrideEnvironmentVariable, previousStore);
            root.Delete(recursive: true);
        }
    }

    private static void AssertWindowTheme(IntPtr child, ApplicationTheme theme)
    {
        Assert.Equal(0, DwmGetWindowAttribute(GetAncestor(child, 2), 20, out int dark, sizeof(int)));
        Assert.Equal(theme == ApplicationTheme.Dark ? 1 : 0, dark);
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(IntPtr window, int attribute, out int value, int size);

    private static void AssertChoiceIsAboveProgress(int processId, IntPtr choiceButton)
    {
        IntPtr dialog = GetAncestor(choiceButton, 2); // GA_ROOT
        Assert.NotEqual(IntPtr.Zero, dialog);
        NativeMethods.EnumWindows((window, _) =>
        {
            NativeMethods.GetWindowThreadProcessId(window, out uint owner);
            if (owner != processId || window == dialog || !NativeMethods.IsWindowVisible(window)) return true;
            var title = new StringBuilder(256);
            NativeMethods.GetWindowText(window, title, title.Capacity);
            if (title.ToString() != "Waiting for your choice…") return true;
            var above = new HashSet<IntPtr>();
            IntPtr previous = NativeMethods.GetWindow(window, 3); // GW_HWNDPREV
            while (previous != IntPtr.Zero && above.Add(previous))
                previous = NativeMethods.GetWindow(previous, 3);
            Assert.True(above.Contains(dialog),
                $"Progress HWND {window:X} covers choice HWND {dialog:X}; choice owner {NativeMethods.GetWindow(dialog, 4):X}.");
            return true;
        }, IntPtr.Zero);
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetAncestor(IntPtr window, uint flags);

    private static async Task<IntPtr> FindButtonAsync(int processId, string text, CancellationToken token)
    {
        while (true)
        {
            IntPtr result = IntPtr.Zero;
            NativeMethods.EnumWindows((window, _) =>
            {
                NativeMethods.GetWindowThreadProcessId(window, out uint owner);
                if (owner != processId || !NativeMethods.IsWindowVisible(window)) return true;
                NativeMethods.EnumChildWindows(window, (child, _) =>
                {
                    var title = new StringBuilder(256);
                    NativeMethods.GetWindowText(child, title, title.Capacity);
                    if (title.ToString() == text && NativeMethods.IsWindowVisible(child)) result = child;
                    return result == IntPtr.Zero;
                }, IntPtr.Zero);
                return result == IntPtr.Zero;
            }, IntPtr.Zero);
            if (result != IntPtr.Zero) return result;
            await Task.Delay(50, token);
        }
    }
}
