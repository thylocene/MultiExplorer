using System.Runtime.InteropServices;

namespace MultiExplorer.Tests;

public sealed class ExplorerPaneVisibilityTests
{
    private static readonly Guid PaneVisibilityId = new("E07010EC-BC17-44C0-97B0-46C7C95B9EDC");
    private static readonly Guid UnknownId = new("00000000-0000-0000-C000-000000000046");

    [Theory]
    [InlineData("893C63D1-45C8-4D17-BE19-223BE71BE365", 0x20002u)] // Preview
    [InlineData("43ABF98B-89B8-472D-B9CE-E69B8229F019", 0x20002u)] // Details
    [InlineData("CB316B22-25F7-42B8-8A09-540D23A43C2F", 0u)]       // Navigation
    [InlineData("D9745868-CA5F-4A76-91CD-F5A129FBB076", 0u)]       // Commands
    [InlineData("65FE56CE-5CFE-4BC4-AD8A-7AE3FE7E8F7C", 0u)]       // Status
    [InlineData("B84F1799-084E-469C-8C21-7B5A1FAC6F02", 0u)]       // Unknown
    public unsafe void BrowserSite_ExposesPanePolicyThroughNativeComVtable(
        string paneId, uint expectedState)
    {
        var site = new BrowserSiteImpl();
        IntPtr service = Marshal.GetComInterfaceForObject(site,
            typeof(NativeMethods.IServiceProvider));
        IntPtr visibility = IntPtr.Zero;
        IntPtr queriedVisibility = IntPtr.Zero;
        try
        {
            Guid serviceId = PaneVisibilityId;
            Guid interfaceId = PaneVisibilityId;
            var queryService = (delegate* unmanaged[Stdcall]<IntPtr, Guid*, Guid*, IntPtr*, int>)
                ((IntPtr*)Marshal.ReadIntPtr(service))[3];
            Assert.Equal(0, queryService(service, &serviceId, &interfaceId, &visibility));
            Assert.NotEqual(IntPtr.Zero, visibility);
            Assert.Equal(0, Marshal.QueryInterface(visibility, ref interfaceId,
                out queriedVisibility));

            var getPaneState = (delegate* unmanaged[Stdcall]<IntPtr, Guid*, uint*, int>)
                ((IntPtr*)Marshal.ReadIntPtr(queriedVisibility))[3];
            Guid pane = new(paneId);
            uint state = uint.MaxValue;
            Assert.Equal(0, getPaneState(queriedVisibility, &pane, &state));
            Assert.Equal(expectedState, state);
        }
        finally
        {
            if (queriedVisibility != IntPtr.Zero) Marshal.Release(queriedVisibility);
            if (visibility != IntPtr.Zero) Marshal.Release(visibility);
            Marshal.Release(service);
            GC.KeepAlive(site);
        }
    }

    [Fact]
    public void BrowserSite_PaneServiceSupportsIUnknownAndRejectsUnsupportedInterfaces()
    {
        var site = new BrowserSiteImpl();
        Guid serviceId = PaneVisibilityId;
        Guid interfaceId = UnknownId;
        Assert.Equal(0, site.QueryService(ref serviceId, ref interfaceId, out IntPtr unknown));
        try
        {
            interfaceId = PaneVisibilityId;
            Assert.Equal(0, Marshal.QueryInterface(unknown, ref interfaceId,
                out IntPtr visibility));
            Marshal.Release(visibility);
        }
        finally
        {
            Marshal.Release(unknown);
        }

        interfaceId = new Guid("FF59741F-5C9A-4B53-96B8-5AD39C3F0B41");
        Assert.Equal(unchecked((int)0x80004002),
            site.QueryService(ref serviceId, ref interfaceId, out IntPtr unsupported));
        Assert.Equal(IntPtr.Zero, unsupported);
    }

    [Fact]
    public void BrowserSite_StillExposesFolderSettingsAndRejectsUnknownServices()
    {
        var site = new BrowserSiteImpl();
        Guid serviceId = new("AE8C987D-8797-4ED3-BE72-2A47DD938DB0");
        Guid interfaceId = serviceId;
        Assert.Equal(0, site.QueryService(ref serviceId, ref interfaceId, out IntPtr settings));
        Marshal.Release(settings);

        serviceId = new Guid("C4DF3F6D-55E7-4DB4-8A8E-C2CF786C9AAA");
        Assert.Equal(unchecked((int)0x80004002),
            site.QueryService(ref serviceId, ref interfaceId, out IntPtr unsupported));
        Assert.Equal(IntPtr.Zero, unsupported);
    }
}
