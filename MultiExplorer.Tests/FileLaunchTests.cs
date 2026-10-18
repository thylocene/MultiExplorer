using System.Diagnostics;
using System.Runtime.InteropServices;

namespace MultiExplorer.Tests;

[Collection("OperationManager")]
public sealed class FileLaunchTests
{
    [Theory]
    [InlineData(@"C:\Tools\FontBase\FontBase.exe", @"C:\Tools\FontBase")]
    [InlineData(@"C:\Program Files\Notepad++\notepad++.exe", @"C:\Program Files\Notepad++")]
    [InlineData(@"C:\資料\app.exe", @"C:\資料")]
    [InlineData(@"\\server\share\Tools\app.exe", @"\\server\share\Tools")]
    [InlineData(@"C:\Shortcuts\app.lnk", @"C:\Shortcuts")]
    [InlineData(@"C:\Documents\report.txt", @"C:\Documents")]
    public void Open_UsesTheSelectedItemsDirectoryAndPreservesShellResolution(
        string path, string expectedDirectory)
    {
        ProcessStartInfo start = FileLaunch.CreateStartInfo(path);

        Assert.Equal(path, start.FileName);
        Assert.Equal(expectedDirectory, start.WorkingDirectory);
        Assert.True(start.UseShellExecute);
        Assert.Empty(start.Verb);
        Assert.Empty(start.Arguments);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" ")]
    public void Open_RejectsAnEmptyTarget(string? path)
        => Assert.ThrowsAny<ArgumentException>(() => FileLaunch.CreateStartInfo(path!));

    [Theory]
    [InlineData(0)]
    [InlineData(unchecked((int)0x80070005))] // Access denied, including security policy.
    [InlineData(unchecked((int)0x800704C7))] // User cancelled elevation.
    public void ShellLaunch_HandlesTheCommandOnceEvenWhenWindowsRejectsIt(int result)
    {
        var menu = new RecordingContextMenu(result);
        const string directory = @"C:\資料\My app";

        bool handled = ShellContextMenu.TryHandleCanonicalShellCommand(menu,
            IntPtr.Zero, "runas", new Point(10, 20), directory);

        Assert.True(handled, "A completed attempt must not request a fallback launch.");
        Assert.Equal(1, menu.InvocationCount);
        Assert.Equal(directory, menu.Invocation.lpDirectory);
        Assert.Equal(directory, menu.Invocation.lpDirectoryW);
        Assert.Equal(0x4000u, menu.Invocation.fMask & 0x4000u);

        // Check the actual native layout, including Unicode directory marshalling.
        IntPtr native = Marshal.AllocHGlobal(Marshal.SizeOf<NativeMethods.CMINVOKECOMMANDINFO>());
        try
        {
            Marshal.StructureToPtr(menu.Invocation, native, false);
            try
            {
                int offset = Marshal.OffsetOf<NativeMethods.CMINVOKECOMMANDINFO>(
                    nameof(NativeMethods.CMINVOKECOMMANDINFO.lpDirectoryW)).ToInt32();
                Assert.Equal(directory, Marshal.PtrToStringUni(Marshal.ReadIntPtr(native, offset)));
            }
            finally
            {
                Marshal.DestroyStructure<NativeMethods.CMINVOKECOMMANDINFO>(native);
            }
        }
        finally
        {
            Marshal.FreeHGlobal(native);
        }
    }

    [Fact]
    public void ShellLaunch_ComFailureDoesNotRequestAnotherLaunch()
    {
        var menu = new RecordingContextMenu(unchecked((int)0x80070005))
        {
            ThrowOnInvoke = true,
        };

        Assert.True(ShellContextMenu.TryHandleCanonicalShellCommand(menu,
            IntPtr.Zero, "runas", Point.Empty, @"C:\Tools\FontBase"));
        Assert.Equal(1, menu.InvocationCount);
    }

    [Fact]
    public void ShellLaunch_MissingCommandAllowsTheOriginalMenuToHandleIt()
    {
        var menu = new RecordingContextMenu(0);

        Assert.False(ShellContextMenu.TryHandleCanonicalShellCommand(menu,
            IntPtr.Zero, "open", Point.Empty, @"C:\Tools\FontBase"));
        Assert.Equal(0, menu.InvocationCount);
    }

    private sealed class RecordingContextMenu(int result) : NativeMethods.IContextMenu
    {
        internal int InvocationCount { get; private set; }
        internal bool ThrowOnInvoke { get; init; }
        internal NativeMethods.CMINVOKECOMMANDINFO Invocation { get; private set; }

        public int QueryContextMenu(IntPtr menu, uint indexMenu,
            uint idCmdFirst, uint idCmdLast, uint flags)
            => NativeMethods.AppendMenu(menu, NativeMethods.MF_STRING,
                idCmdFirst, "Run as administrator") ? 1 : unchecked((int)0x80004005);

        public int InvokeCommand(ref NativeMethods.CMINVOKECOMMANDINFO invocation)
        {
            InvocationCount++;
            Invocation = invocation;
            if (ThrowOnInvoke)
                throw new COMException("Access denied", result);
            return result;
        }

        public int GetCommandString(UIntPtr command, uint type, IntPtr reserved,
            IntPtr name, uint capacity)
        {
            char[] verb = "runas\0".ToCharArray();
            Marshal.Copy(verb, 0, name, verb.Length);
            return 0;
        }
    }
}
