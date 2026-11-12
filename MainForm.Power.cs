namespace MultiExplorer;

public partial class MainForm
{
    private const int WmPowerBroadcast = 0x0218;

    private void LogPowerNotification(IntPtr notification)
    {
        string? state = notification.ToInt64() switch
        {
            0x0004 => "Suspending",
            0x0007 => "Resumed with user input",
            0x0012 => "Resumed automatically",
            _ => null,
        };
        if (state is null) return;
        AppLog.Debug(null, "Power state",
            $"{state}; app={typeof(MainForm).Assembly.GetName().Version}; visible={Visible}; tray={_isInSystemTray}; Direct3D={_settings.UseDirect3DRendering}.");
    }
}
