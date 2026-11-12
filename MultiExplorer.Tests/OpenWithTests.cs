using System.Runtime.InteropServices;

namespace MultiExplorer.Tests;

public sealed class OpenWithTests
{
    [Theory]
    [InlineData("openas", 0, true)]
    [InlineData("OpenAs", 0, true)]
    [InlineData("openas", 1, true)]
    [InlineData("openas", unchecked((int)0x800704C7), true)]
    [InlineData("openas", unchecked((int)0x80004004), true)]
    [InlineData("openas", unchecked((int)0x80070005), false)]
    public void Chooser_InvokesOriginalContextAndDynamicIdOnce(string verb, int result, bool expected)
    {
        var original = new RecordingContext(result);
        const uint dynamicOffset = 82;
        var point = new Point(160, 280);
        const string directory = @"C:\資料\Résumé folder";
        Assert.Equal(expected, ShellContextMenu.InvokeSelectedCommand(original, 42,
            dynamicOffset, verb, point,
            executeCanonicalCommand: _ => throw new InvalidOperationException(
                "The full chooser must bypass application overrides and live re-querying."),
            workingDirectory: directory));

        Assert.Equal(1, original.Calls);
        Assert.Equal((nint)dynamicOffset, original.Invocation.lpVerb);
        Assert.Equal((nint)dynamicOffset, original.Invocation.lpVerbW);
        Assert.Equal((nint)42, original.Invocation.hwnd);
        Assert.Equal(directory, original.Invocation.lpDirectoryW);
        Assert.Equal((uint)Marshal.SizeOf<NativeMethods.CMINVOKECOMMANDINFO>(), original.Invocation.cbSize);
        Assert.Equal(0x20004000u, original.Invocation.fMask);
        Assert.Equal(point.X, original.Invocation.ptInvoke.x);
        Assert.Equal(point.Y, original.Invocation.ptInvoke.y);
    }

    [Theory]
    [InlineData("")]
    [InlineData("open")]
    [InlineData("properties")]
    public void UnhandledCommands_KeepTheirOriginalContextAndId(string verb)
    {
        var original = new RecordingContext(0);
        int overrides = 0;
        Assert.True(ShellContextMenu.InvokeSelectedCommand(original, 42, 89, verb,
            new Point(10, 20), _ => { overrides++; return false; }));
        Assert.Equal(verb.Length == 0 ? 0 : 1, overrides);
        Assert.Equal(1, original.Calls);
        Assert.Equal((nint)89, original.Invocation.lpVerbW);
    }

    [Fact]
    public void ApplicationCommands_StillRunWithoutInvokingTheShellAgain()
    {
        var original = new RecordingContext(0);
        int overrides = 0;
        Assert.True(ShellContextMenu.InvokeSelectedCommand(original, 42, 12,
            "copyaspath", new Point(10, 20), verb =>
            {
                Assert.Equal("copyaspath", verb);
                overrides++;
                return true;
            }));
        Assert.Equal(1, overrides);
        Assert.Equal(0, original.Calls);
    }

    [Theory]
    [InlineData(1, "openas", false)]
    [InlineData(1, "OpenAs", false)]
    [InlineData(0, "openas", false)]
    [InlineData(2, "openas", false)]
    [InlineData(1, "", false)]
    [InlineData(1, "open", true)]
    [InlineData(1, "runas", true)]
    [InlineData(1, "properties", true)]
    public void LiveSelection_DoesNotRequeryTheDynamicChooser(int count, string verb, bool expected)
        => Assert.Equal(expected, ShellContextMenu.CanUseLiveSelectionContext(count, verb));

    private sealed class RecordingContext(int result) : NativeMethods.IContextMenu
    {
        internal int Calls { get; private set; }
        internal NativeMethods.CMINVOKECOMMANDINFO Invocation { get; private set; }

        public int QueryContextMenu(nint menu, uint index, uint first, uint last, uint flags)
            => throw new InvalidOperationException("Do not re-query a populated dynamic menu.");

        public int GetCommandString(nuint command, uint type, nint reserved, nint name, uint capacity)
            => throw new InvalidOperationException("The selected command has already been identified.");

        public int InvokeCommand(ref NativeMethods.CMINVOKECOMMANDINFO invocation)
        {
            Calls++;
            Invocation = invocation;
            return result;
        }
    }
}

