namespace MultiExplorer.Tests;

[Collection(nameof(ThemePaletteCollection))]
public sealed class ArchiveNotificationTests
{
    [Fact]
    public Task FinishingNotificationKeepsIconWhenWindowMovesToTray() =>
        PanelInitialLoadingTests.RunOnStaAsync(async owner =>
        {
            using var icon = new NotifyIcon();
            bool inTray = false;
            using var notifier = new ArchiveErrorNotifier(owner, icon, () => inTray);
            Task notification = notifier.ShowSuccessNotificationAsync(@"C:\fixture\output.zip");
            Assert.True(icon.Visible);
            inTray = true;
            await notification;
            Assert.True(icon.Visible);
        });

    [Fact]
    public Task BackgroundNotificationUsesOwnerThreadAndCurrentWindowState() =>
        PanelInitialLoadingTests.RunOnStaAsync(async owner =>
        {
            using var icon = new NotifyIcon();
            int ownerThread = Environment.CurrentManagedThreadId;
            int visibilityThread = 0;
            using var notifier = new ArchiveErrorNotifier(owner, icon, () =>
            {
                visibilityThread = Environment.CurrentManagedThreadId;
                return false;
            });
            await Task.Run(() => notifier.ShowSuccessNotificationAsync(@"C:\fixture\output.zip"));
            Assert.Equal(ownerThread, visibilityThread);
            Assert.False(icon.Visible);
        });
}

