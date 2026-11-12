using System.Runtime.InteropServices;

namespace MultiExplorer;

// ExplorerBrowser obtains this host callback through SID_ExplorerPaneVisibility.
// This is implemented by managed code, so it must not have ComImport.
[ComVisible(true)]
[Guid("E07010EC-BC17-44C0-97B0-46C7C95B9EDC")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IExplorerPaneVisibility
{
    [PreserveSig]
    int GetPaneState(ref Guid pane, out uint state);
}

[ComVisible(true)]
[ClassInterface(ClassInterfaceType.None)]
internal sealed class ExplorerPaneVisibility : IExplorerPaneVisibility
{
    internal static readonly Guid ServiceId = typeof(IExplorerPaneVisibility).GUID;
    private static readonly Guid PreviewPane = new("893C63D1-45C8-4D17-BE19-223BE71BE365");
    private static readonly Guid DetailsPane = new("43ABF98B-89B8-472D-B9CE-E69B8229F019");
    private const uint DefaultOff = 0x2;
    private const uint Force = 0x20000;

    public int GetPaneState(ref Guid pane, out uint state)
    {
        // MultiExplorer supplies these panes itself. Ignore persisted Shell
        // visibility and prevent native commands from opening a second pane.
        // EPS_DONTCARE leaves navigation and all other Shell panes unchanged.
        state = pane == PreviewPane || pane == DetailsPane
            ? Force | DefaultOff
            : 0;
        return 0;
    }
}
