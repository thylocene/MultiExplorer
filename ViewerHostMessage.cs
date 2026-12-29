namespace MultiExplorer.ViewerHost;

internal sealed class ViewerHostMessage
{
    public string Type { get; set; } = string.Empty;
    public int RequestId { get; set; }
    public string? Path { get; set; }
    public string? SourcePath { get; set; }
    public string? Fragment { get; set; }
    public string? LinkText { get; set; }
    public string? Renderer { get; set; }
    public string? Error { get; set; }
    public string? CapturePath { get; set; }
    public string? DocumentText { get; set; }
    public string[]? Plugins { get; set; }
    public long OwnerHandle { get; set; }
    public long ParentHandle { get; set; }
    public long WindowHandle { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }
    public int ResizeNotifications { get; set; }
    public string? ApplicationType { get; set; }
    public bool IsBusy { get; set; }
    public bool Dark { get; set; }
    public bool Offscreen { get; set; }
    public string? Background { get; set; }
    public string? Foreground { get; set; }
    public string? ContentBackground { get; set; }
    public string[]? TableCellForegrounds { get; set; }
    public string? Theme { get; set; }
    public string? BrowserTheme { get; set; }
    public double DocumentPageWidth { get; set; }
    public double DocumentViewportWidth { get; set; }
    public int DocumentPixelWidth { get; set; }
    public string? MediaLoadedBehavior { get; set; }
    public string? MediaUnloadedBehavior { get; set; }
    public long MediaPositionTicks { get; set; }
    public int MediaOpenedCount { get; set; }
    public bool MediaIsPlaying { get; set; }
    public int ZoomPercent { get; set; }
    public bool ImageZoomAvailable { get; set; }
    public bool ImageCopyAvailable { get; set; }
    public bool ImageInfoAvailable { get; set; }
    public bool ImageBackgroundAvailable { get; set; }
    public string? ImageAction { get; set; }
    public string? ImageInfo { get; set; }
}
