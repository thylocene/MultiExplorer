using System.Reflection;

namespace MultiExplorer.Tests;

[Collection(nameof(ThemePaletteCollection))]
public sealed class ShellWebNavigationTests
{
    private const string Device = ShellWebNavigation.NetworkFolder + "\\Provider\\Microsoft.Networking.WSD//urn:uuid:fixture";

    [Theory]
    [InlineData("https://192.168.1.103/PRESENTATION")]
    [InlineData("http://192.168.1.103:80/PRESENTATION/")]
    [InlineData("https://example.invalid/device?q=a%26b#status")]
    public void WebTargets_RetainTheirProtocolAndPath(string url)
        => Assert.Equal(new Uri(url).AbsoluteUri, ShellWebNavigation.GetTarget(url, _ => throw new InvalidOperationException()));

    [Theory]
    [InlineData(null)]
    [InlineData(@"C:\files")]
    [InlineData(@"\\server\share")]
    [InlineData("file:///C:/files")]
    [InlineData("javascript:alert(1)")]
    [InlineData("ms-settings:printers")]
    [InlineData(ShellWebNavigation.NetworkFolder)]
    public void OtherLocations_AreNotLaunchedAsWebpages(string? path)
        => Assert.Null(ShellWebNavigation.GetTarget(path, _ => throw new InvalidOperationException()));

    [Fact]
    public void NetworkDevice_UsesItsPresentationPropertyOnlyForWebProtocols()
    {
        Assert.Equal("https://192.0.2.1/PRESENTATION", ShellWebNavigation.GetTarget(Device, _ => "https://192.0.2.1/PRESENTATION"));
        Assert.Null(ShellWebNavigation.GetTarget(Device, _ => "file:///C:/private.txt"));
        Assert.Null(ShellWebNavigation.GetTarget(Device, _ => null));
    }

    [OptionalFact("MULTIEXPLORER_DEVICE_METADATA_FIXTURES")]
    [Trait("Category", "Integration")]
    public void DesignatedNetworkDevices_PresentationMetadataIsReadableWithoutLaunchingTheirPages()
    {
        string fixtures = OptionalTestEnvironment.Require("MULTIEXPLORER_DEVICE_METADATA_FIXTURES");
        using var document = System.Text.Json.JsonDocument.Parse(File.ReadAllText(fixtures));
        foreach (System.Text.Json.JsonElement device in document.RootElement.EnumerateArray())
            Assert.Equal(new Uri(device.GetProperty("Url").GetString()!).AbsoluteUri,
                ShellWebNavigation.GetTarget(device.GetProperty("Path").GetString()));
    }

    [Fact]
    public Task BrowserWebHandoff_PreservesFolderAndPendingNavigation() => PanelInitialLoadingTests.RunOnStaAsync(async form =>
    {
        var opened = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var host = new ExplorerHost(ShellWebNavigation.NetworkFolder, url => opened.TrySetResult(url)) { Dock = DockStyle.Fill };
        form.Controls.Add(host);
        const BindingFlags fields = BindingFlags.Instance | BindingFlags.NonPublic;
        typeof(ExplorerHost).GetField("_pendingNavigationPath", fields)!.SetValue(host, ShellWebNavigation.NetworkFolder);
        Assert.True(host.TryOpenWebPage("https://192.168.1.103/PRESENTATION"));
        Assert.Equal("https://192.168.1.103/PRESENTATION", await opened.Task.WaitAsync(TimeSpan.FromSeconds(3)));
        Assert.Equal(ShellWebNavigation.NetworkFolder, host.GetCurrentPath());
        Assert.Equal(ShellWebNavigation.NetworkFolder, typeof(ExplorerHost).GetField("_pendingNavigationPath", fields)!.GetValue(host));
        Assert.False(host.TryOpenWebPage(@"\\server\share"));
        Assert.False(host.TryHandleNetworkDeviceCommand("https://192.0.2.1/", "properties"));
        Assert.True(host.TryHandleNetworkDeviceCommand("https://192.0.2.1/", "open"));
    });
}
