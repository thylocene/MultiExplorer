// GPL-3.0-or-later. Uses QuickLook plug-ins without starting the QuickLook application.
using System.ComponentModel;
using System.IO.Pipes;
using System.Reflection;
using System.Text;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using QuickLook.Common.Plugin;

namespace MultiExplorer.ViewerHost;

internal sealed class RendererApplication(string pipeName, string log) : Application
{
    private readonly ViewerAppearance _appearance = new(message => Program.Trace(log, message));
    private readonly JavaScriptSerializer _json = new();
    private readonly SemaphoreSlim _writeGate = new(1, 1);
    private readonly CancellationTokenSource _lifetime = new();
    private bool _dark;
    private sealed class PluginEntry(Type type, int priority)
    {
        internal Type Type { get; } = type;
        internal int Priority { get; } = priority;
    }
    private readonly List<PluginEntry> _pluginEntries = [];
    private readonly Dictionary<string, string> _pluginFiles = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _loadedPluginFiles = new(StringComparer.OrdinalIgnoreCase);
    private NamedPipeClientStream? _pipe;
    private StreamWriter? _writer;
    private PreviewContentWindow? _window;
    private ViewerKeyboardHook? _keyboard;
    private IViewer? _plugin;
    private string? _path;
    private string? _renderedPath;
    private string? _fragment;
    private bool _closing;
    private bool _resetting;
    private int _openRequest;
    private IntPtr _owner;
    private FrameworkElement? _mediaElement;
    private EventInfo? _mediaOpenedEvent;
    private RoutedEventHandler? _mediaOpenedHandler;
    private int _mediaOpenedCount;
    private Control? _imageZoomPanel;
    private PropertyChangedEventHandler? _imageZoomHandler;
    private bool _offscreenMedia;
    private int _resizeNotifications;

    internal void InitializeRendererResources()
    {
        _appearance.WebDocumentReady += WebDocumentReady;
        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        foreach (string name in new[] { "Wpf.Ui", "Wpf.Ui.Violeta" })
        {
            Assembly styles = Assembly.Load(name);
            foreach (string dictionary in new[] { "ThemesDictionary", "ControlsDictionary" })
            {
                Type resource = styles.GetExportedTypes().Single(type => type.Name == dictionary);
                Resources.MergedDictionaries.Add((ResourceDictionary)Activator.CreateInstance(resource)!);
            }
        }
        Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("/QuickLook.Common;component/Styles/ScrollBarStyleDictionary.xaml", UriKind.Relative),
        });
        Resources["SegoeMDL2"] = new FontFamily("Segoe MDL2 Assets");
        Resources["SegoeFluent"] = new FontFamily("Segoe Fluent Icons");
    }

    protected override async void OnStartup(StartupEventArgs e)
    {
        try
        {
            Program.Trace(log, "Renderer dispatcher entered startup.");
            base.OnStartup(e);
            DispatcherUnhandledException += (_, error) =>
            {
                error.Handled = true;
                Program.Trace(log, error.Exception.ToString());
                _ = SendAsync(new() { Type = "Error", RequestId = _openRequest, Error = error.Exception.Message });
            };
            _pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
            Program.Trace(log, "Connecting renderer pipe.");
            await _pipe.ConnectAsync(20000, _lifetime.Token);
            Program.Trace(log, "Renderer pipe connected; discovering bundled plug-ins.");
            _writer = new StreamWriter(_pipe, new UTF8Encoding(false), 4096, leaveOpen: true) { AutoFlush = true };
            using var reader = new StreamReader(_pipe, Encoding.UTF8, true, 4096, leaveOpen: true);
            // Load reusable rendering resources only. Never instantiate QuickLook.App,
            // its preview window, global selection hooks, public pipe or tray services.
            DiscoverPlugins();
            await PrepareWindowResourcesAsync();
            await SendAsync(new()
            {
                Type = "Ready", Plugins = _pluginFiles.Keys.Select(name => name + ".Plugin").ToArray(),
                ApplicationType = GetType().FullName,
            });
            Program.Trace(log, "MultiExplorer content renderer ready.");
            while (!_lifetime.IsCancellationRequested && _pipe.IsConnected)
            {
                string? line = await reader.ReadLineAsync();
                if (line is null) break;
                await HandleAsync(_json.Deserialize<ViewerHostMessage>(line));
            }
            Shutdown();
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { Shutdown(); }
        catch (Exception ex)
        {
            Program.Trace(log, ex.ToString());
            await SendAsync(new() { Type = "Error", Error = ex.GetBaseException().Message });
            Shutdown(1);
        }
    }

    private void DiscoverPlugins()
    {
        string folder = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "QuickLook.Plugin");
        foreach (string directory in Directory.GetDirectories(folder))
        {
            string file = Path.Combine(directory, Path.GetFileName(directory) + ".dll");
            if (File.Exists(file)) _pluginFiles.Add(Path.GetFileNameWithoutExtension(file), file);
        }
        if (_pluginFiles.Count == 0)
            throw new IOException("No bundled preview plug-ins were found.");
    }

    private async Task PrepareWindowResourcesAsync()
    {
        // Window creation and theme setup otherwise happen on the first file's path.
        // Exercise them without loading user content or activating a preview window.
        Program.Trace(log, "Preparing shared preview window resources.");
        Window? preparation = null;
        try
        {
            await _appearance.ApplyThemeAsync(false, _lifetime.Token);
            preparation = new Window
            {
                Style = null, AllowsTransparency = false,
                Width = 1, Height = 1, Left = -32000, Top = -32000,
                WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize,
                ShowActivated = false, ShowInTaskbar = false,
                WindowStartupLocation = WindowStartupLocation.Manual,
            };
            preparation.Show();
            preparation.UpdateLayout();
            await Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.ContextIdle);
            Program.Trace(log, "Shared preview window resources prepared.");
        }
        catch (Exception ex)
        {
            Program.Trace(log, "Deferring shared window setup to the interactive preview: " + ex);
        }
        finally
        {
            preparation?.Close();
            if (ReferenceEquals(MainWindow, preparation)) MainWindow = null;
        }
    }

    private void LoadPluginTypes(IEnumerable<string> names)
    {
        foreach (string name in names)
        {
            if (!_pluginFiles.TryGetValue(name, out string? file) || !_loadedPluginFiles.Add(file)) continue;
            try
            {
                Program.Trace(log, "Loading plug-in " + Path.GetFileName(file) + ".");
                Assembly assembly = Assembly.LoadFrom(file);
                Type? entryPoint = assembly.GetType(Path.GetFileNameWithoutExtension(file) + ".Plugin",
                    throwOnError: false, ignoreCase: false);
                if (entryPoint is null || entryPoint.IsAbstract || !typeof(IViewer).IsAssignableFrom(entryPoint))
                    throw new TypeLoadException("The bundled plug-in has no supported Plugin entry point: " + file);
                int priority = 0;
                try { if (Activator.CreateInstance(entryPoint) is IViewer probe) priority = probe.Priority; } catch { }
                _pluginEntries.Add(new PluginEntry(entryPoint, priority));
                Program.Trace(log, "Plug-in ready: " + entryPoint.FullName + ".");
            }
            catch (Exception ex)
            {
                Program.Trace(log, "Could not load plug-in " + Path.GetFileName(file) + ": " + ex);
            }
        }
        _pluginEntries.Sort((first, second) => second.Priority.CompareTo(first.Priority));
    }

    private IViewer? SelectPlugin(string path)
    {
        var candidates = new HashSet<string>(ViewerPluginHints.FindCandidates(path), StringComparer.OrdinalIgnoreCase);
        LoadPluginTypes(candidates);
        IViewer? preferred = CreateFirstHandler(candidates, path);
        if (preferred is not null) return preferred;
        LoadPluginTypes(_pluginFiles.Keys);
        if (_pluginEntries.Count == 0)
            throw new IOException("No bundled preview plug-ins could be loaded. See the renderer log for details.");
        return CreateFirstHandler(null, path);
    }

    private IViewer? CreateFirstHandler(HashSet<string>? namespaceFilter, string path)
    {
        foreach (PluginEntry entry in _pluginEntries)
        {
            if (namespaceFilter is not null && !namespaceFilter.Contains(entry.Type.Namespace!)) continue;
            IViewer? plugin = null;
            try
            {
                plugin = (IViewer)Activator.CreateInstance(entry.Type)!;
                if (!IsPluginInstaller(plugin)) plugin.Init();
                if (!plugin.CanHandle(path))
                {
                    try { plugin.Cleanup(); } catch { }
                    if (plugin is IDisposable disposable) disposable.Dispose();
                    continue;
                }
                return plugin;
            }
            catch (Exception ex)
            {
                Program.Trace(log, entry.Type.Name + " declined preview: " + ex.Message);
                try { plugin?.Cleanup(); } catch { }
                if (plugin is IDisposable disposable) try { disposable.Dispose(); } catch { }
            }
        }
        return null;
    }

    private async Task HandleAsync(ViewerHostMessage message)
    {
        try
        {
            switch (message.Type)
            {
                case "Open": await OpenAsync(message); break;
                case "Clear":
                    CleanupPlugin();
                    _path = null;
                    _renderedPath = null;
                    await SendAsync(new() { Type = "Cleared", RequestId = message.RequestId });
                    break;
                case "Reset":
                    ResetPreview();
                    await SendAsync(new() { Type = "Cleared", RequestId = message.RequestId });
                    break;
                case "Resize":
                    _window?.ResizeViewport(message.Width, message.Height);
                    _resizeNotifications++;
                    break;
                case "Theme":
                    _dark = message.Dark;
                    await _appearance.ApplyThemeAsync(message.Dark, _lifetime.Token);
                    if (_window?.Context.ViewerContent as Control is { } themedContent
                        && IsImagePanel(themedContent))
                        ThemeImageMetadata(themedContent, message.Dark);
                    break;
                case "Inspect": await SendAsync(await DescribeAsync(message)); break;
                case "Zoom": ApplyImageZoom(message.ZoomPercent); break;
                case "ImageAction": ActivateImageAction(message.ImageAction); break;
                case "ActivateLink": await ActivateLinkAsync(message); break;
                case "Close": _closing = true; Shutdown(); break;
            }
        }
        catch (Exception ex)
        {
            Program.Trace(log, ex.ToString());
            await SendAsync(new() { Type = "Error", RequestId = message.RequestId, Error = ex.GetBaseException().Message });
        }
    }

    private async Task OpenAsync(ViewerHostMessage message)
    {
        Program.Trace(log, "Opening preview: " + message.Path);
        if (string.IsNullOrWhiteSpace(message.Path)) throw new ArgumentException("A preview path is required.");
        _dark = message.Dark;
        bool exists = await Task.Run(() => File.Exists(message.Path) || Directory.Exists(message.Path), _lifetime.Token);
        if (!exists) throw new FileNotFoundException("The selected file is no longer available.", message.Path);
        if (message.ParentHandle == 0) throw new ArgumentException("A MultiExplorer preview surface is required.");
        _openRequest = message.RequestId;
        _owner = new IntPtr(message.OwnerHandle);
        _offscreenMedia = message.Offscreen;
        CleanupPlugin();
        if (_window is null)
        {
            Program.Trace(log, "Creating and attaching the preview content window.");
            var previewWindow = new PreviewContentWindow(new IntPtr(message.ParentHandle), message.Width, message.Height, message.Dark);
            _window = previewWindow;
            MainWindow = previewWindow;
            previewWindow.Closed += (_, _) =>
            {
                if (_closing || _resetting) return;
                int request = _openRequest;
                _window = null;
                ResetPreview();
                _ = SendAsync(new() { Type = "Closed", RequestId = request });
            };
            previewWindow.PreviewKeyDown += (_, key) =>
            {
                if (PreviewKeyboardPolicy.IsCloseKey(key.Key, Keyboard.Modifiers))
                { key.Handled = true; if (!key.IsRepeat) previewWindow.Close(); }
            };
            previewWindow.Context.PropertyChanged += (_, change) =>
            {
                if (!ReferenceEquals(_window, previewWindow)) return;
                if (change.PropertyName == nameof(ContextObject.ViewerContent))
                {
                    PrepareMediaPlayback(_window.Context.ViewerContent as Control);
                    PrepareImageZoom(_window.Context.ViewerContent as Control);
                }
                if (change.PropertyName is nameof(ContextObject.Title) or nameof(ContextObject.IsBusy))
                {
                    string title = _window.Context.Title;
                    if (_path is not null && _renderedPath is not null && _path != _renderedPath)
                        title = title.Replace(Path.GetFileName(_renderedPath), Path.GetFileName(_path));
                    _ = SendAsync(new() { Type = "Status", RequestId = _openRequest,
                        Path = _path, DocumentText = title, IsBusy = _window.Context.IsBusy,
                        ImageZoomAvailable = _imageZoomPanel is not null });
                }
            };
            _window.Show();
            Program.Trace(log, "Preview content window attached.");
            _keyboard = new ViewerKeyboardHook(() => Dispatcher.BeginInvoke((Action)(() => _window?.Close())),
                () => _owner);
        }
        _window.Context.Reset();
        await _appearance.ApplyThemeAsync(message.Dark, _lifetime.Token);
        _path = message.SourcePath ?? message.Path;
        _renderedPath = message.Path;
        _fragment = message.Fragment;
        Program.Trace(log, "Selecting the preview plug-in.");
        _plugin = SelectPlugin(message.Path!); // Validated above; net462 lacks nullable flow annotations.
        _appearance.Attach(_window, _plugin, _path!);
        if (_plugin is null)
        {
            _window.Context.ViewerContent = new TextBlock { Text = "A rendered preview is not available for this file type.", Margin = new Thickness(24), TextWrapping = TextWrapping.Wrap };
            _window.Context.IsBusy = false;
        }
        else
        {
            if (_plugin.GetType().Namespace?.EndsWith("VideoViewer", StringComparison.Ordinal) == true)
                Assembly.LoadFrom(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "QuickLook.exe"));
            try
            {
                RenderWithPlugin(_plugin, message.Path!);
            }
            catch (Exception ex)
            {
                Program.Trace(log, "Retrying preview with a fresh plug-in instance: " + ex);
                _appearance.Detach();
                try { _plugin.Cleanup(); } catch { }
                if (_plugin is IDisposable disposable) try { disposable.Dispose(); } catch { }
                _window.Context.Reset();
                await _appearance.ApplyThemeAsync(message.Dark, _lifetime.Token);
                _plugin = (IViewer)Activator.CreateInstance(_plugin.GetType())!;
                if (!IsPluginInstaller(_plugin)) _plugin.Init();
                _appearance.Attach(_window, _plugin, _path!);
                RenderWithPlugin(_plugin, message.Path!);
            }
            if (_offscreenMedia && _mediaElement is { } media)
                media.GetType().GetProperty("Volume")?.SetValue(media, 0d);
        }
        _window.ResizeViewport(message.Width, message.Height);
        Program.Trace(log, "Waiting for initial preview layout.");
        await Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.ContextIdle);
        if (_path != _renderedPath && _window.Context.ViewerContent is Control document
            && _plugin?.GetType().Namespace?.EndsWith("PDFViewer", StringComparison.Ordinal) == true)
            await FitOfficeDocumentWidthAsync(document, message.RequestId);
        await SendAsync(new()
        {
            Type = "Opened", RequestId = message.RequestId, Path = _path, SourcePath = _renderedPath,
            Renderer = _plugin?.GetType().FullName ?? "MultiExplorer.FileInformation",
            IsBusy = _window.Context.IsBusy,
            ImageZoomAvailable = _imageZoomPanel is not null,
            ImageCopyAvailable = IsImagePanel(_window.Context.ViewerContent as Control),
            ImageInfoAvailable = IsImagePanel(_window.Context.ViewerContent as Control),
            ImageBackgroundAvailable = IsImagePanel(_window.Context.ViewerContent as Control),
            WindowHandle = _window.NativeHandle.ToInt64(), ApplicationType = GetType().FullName,
        });
        Program.Trace(log, "Rendered inside MultiExplorer: " + message.Path);
    }

    private void RenderWithPlugin(IViewer plugin, string path)
    {
        _window!.Context.IsBusy = true;
        Program.Trace(log, "Preparing content with " + plugin.GetType().FullName + ".");
        plugin.Prepare(path, _window.Context);
        Program.Trace(log, "Creating preview content.");
        plugin.View(path, _window.Context);
        Program.Trace(log, "Preview content created.");
    }

    private void PrepareMediaPlayback(Control? content)
    {
        DetachMediaPlayback();
        if (content?.GetType().Namespace?.EndsWith("VideoViewer", StringComparison.Ordinal) != true
            || content.FindName("mediaElement") is not FrameworkElement media)
            return;

        // The plug-in explicitly starts playback. WPFMediaKit also defaults to
        // Play on load and Close on unload: embedding/layout can then restart
        // the graph at the beginning. Let the plug-in own playback and cleanup.
        foreach (string name in new[] { "LoadedBehavior", "UnloadedBehavior" })
        {
            PropertyInfo? property = media.GetType().GetProperty(name);
            if (property?.PropertyType.IsEnum == true)
                property.SetValue(media, Enum.Parse(property.PropertyType, "Manual"));
        }
        _mediaElement = media;
        _mediaOpenedCount = 0;
        _mediaOpenedEvent = media.GetType().GetEvent("MediaOpened");
        _mediaOpenedHandler = (_, _) => _mediaOpenedCount++;
        _mediaOpenedEvent?.AddEventHandler(media, _mediaOpenedHandler);
        if (_offscreenMedia) media.GetType().GetProperty("Volume")?.SetValue(media, 0d);
    }

    private void DetachMediaPlayback()
    {
        if (_mediaElement is not null && _mediaOpenedHandler is not null)
            _mediaOpenedEvent?.RemoveEventHandler(_mediaElement, _mediaOpenedHandler);
        _mediaElement = null;
        _mediaOpenedEvent = null;
        _mediaOpenedHandler = null;
        _mediaOpenedCount = 0;
    }

    private async Task FitOfficeDocumentWidthAsync(Control document, int requestId)
    {
        const BindingFlags fields = BindingFlags.Instance | BindingFlags.NonPublic;
        for (int attempt = 0; attempt < 100; attempt++)
        {
            if (_lifetime.IsCancellationRequested || requestId != _openRequest || _window?.Context.ViewerContent != document) return;
            document.UpdateLayout();
            FrameworkElement? page = document.FindName("pagePanel") as FrameworkElement;
            object? wrapper = document.GetType().GetProperty("PdfDocumentWrapper")?.GetValue(document);
            object? pdf = wrapper?.GetType().GetProperty("PdfDocument")?.GetValue(wrapper);
            int current = (int)(document.GetType().GetProperty("CurrentPage")?.GetValue(document) ?? -1);
            if (page?.ActualWidth > 50 && page.ActualHeight > 50 && current >= 0
                && pdf?.GetType().GetProperty("PageSizes")?.GetValue(pdf) is System.Collections.IList sizes && current < sizes.Count)
            {
                object size = sizes[current];
                double paperWidth = Convert.ToDouble(size.GetType().GetProperty("Width")!.GetValue(size));
                double paperHeight = Convert.ToDouble(size.GetType().GetProperty("Height")!.GetValue(size));
                double width = Math.Max(1, page.ActualWidth - SystemParameters.VerticalScrollBarWidth - 16);
                double factor = width / paperWidth;
                double fitted = Math.Min(page.ActualWidth / paperWidth, page.ActualHeight / paperHeight);
                // The pinned PDF plug-in has delayed, snapping image-zoom events.
                // Set its absolute page render factor and rerasterize immediately;
                // later zoom events then preserve this factor at their reset value 1.
                Type type = document.GetType();
                type.GetField("_initPage", fields)!.SetValue(document, false);
                type.GetField("_minZoomFactor", fields)!.SetValue(document, fitted * 0.1);
                type.GetField("_maxZoomFactor", fields)!.SetValue(document, Math.Max(fitted * 5, factor));
                type.GetField("_viewRenderFactor", fields)!.SetValue(document, factor);
                page.GetType().GetProperty("ZoomToFit")!.SetValue(page, false);
                page.GetType().GetMethod("ResetZoom")!.Invoke(page, null);
                type.GetMethod("ReRenderCurrentPage", fields)!.Invoke(document, null);
                page.GetType().GetMethod("SetScrollPosition", [typeof(Point)])!.Invoke(page, [new Point(0, 0)]);
                if (page.GetType().GetProperty("Source")?.GetValue(page) is BitmapSource rendered)
                    Program.Trace(log, $"Office page width: {rendered.Width:F1} of {page.ActualWidth:F1}; pixels {rendered.PixelWidth}.");
                return;
            }
            await Task.Delay(20, _lifetime.Token);
        }
        Program.Trace(log, "Office page-width zoom was unavailable before the document finished loading.");
    }
    private WebView2? CurrentBrowser => (_window?.Context.ViewerContent as ContentControl)?.Content as WebView2
        ?? (_window is { } window ? Descendants(window).OfType<WebView2>().FirstOrDefault() : null);

    private async void WebDocumentReady(object? sender, EventArgs e)
    {
        try
        {
            if (CurrentBrowser?.CoreWebView2 is { } browser && !string.IsNullOrEmpty(_fragment))
                await browser.ExecuteScriptAsync("document.getElementById(decodeURIComponent(" + _json.Serialize(_fragment) + "))?.scrollIntoView()");
        }
        catch (Exception ex) { Program.Trace(log, "Could not navigate the web preview fragment: " + ex); }
    }

    private async Task ActivateLinkAsync(ViewerHostMessage message)
    {
        if (CurrentBrowser?.CoreWebView2 is not { } browser)
            throw new InvalidOperationException("The preview does not contain a web document.");
        string text = _json.Serialize(message.LinkText);
        string result = await browser.ExecuteScriptAsync("(() => { const link = Array.from(document.querySelectorAll('a[href]')).find(a => a.textContent.trim() === "
            + text + "); if (!link) return false; link.click(); return true; })()");
        if (result != "true") throw new InvalidOperationException("The requested preview link was not found.");
        await SendAsync(new() { Type = "LinkActivated", RequestId = message.RequestId });
    }

    private void PrepareImageZoom(Control? content)
    {
        DetachImageZoom();
        if (content?.GetType().FullName != "QuickLook.Plugin.ImageViewer.ImagePanel") return;
        Type type = content.GetType();
        type.GetProperty("MinZoomFactor")?.SetValue(content, 0.1d);
        type.GetProperty("MaxZoomFactor")?.SetValue(content, 8d);
        type.GetProperty("ShowZoomLevelInfo")?.SetValue(content, false);
        HideImagePanelActions(content);
        ThemeImageMetadata(content, _dark);
        if (content is not INotifyPropertyChanged notifier) return;
        PropertyChangedEventHandler handler = (_, change) =>
        {
            if (change.PropertyName != "ZoomFactor") return;
            if (!ReferenceEquals(_window?.Context.ViewerContent, content)) return;
            double factor = Convert.ToDouble(type.GetProperty("ZoomFactor")?.GetValue(content) ?? 1d);
            _ = SendAsync(new() { Type = "ZoomChanged", RequestId = _openRequest,
                ZoomPercent = ZoomPercentFromFactor(factor) });
        };
        _imageZoomPanel = content;
        _imageZoomHandler = handler;
        notifier.PropertyChanged += handler;
        _ = Dispatcher.BeginInvoke(new Action(() =>
        {
            if (!ReferenceEquals(_window?.Context.ViewerContent, content)) return;
            double factor = Convert.ToDouble(type.GetProperty("ZoomFactor")?.GetValue(content) ?? 1d);
            _ = SendAsync(new() { Type = "ZoomChanged", RequestId = _openRequest,
                ZoomPercent = ZoomPercentFromFactor(factor) });
        }));
    }

    private static bool IsImagePanel(Control? content) =>
        content?.GetType().FullName == "QuickLook.Plugin.ImageViewer.ImagePanel";

    private static void ThemeImageMetadata(Control content, bool dark)
    {
        if (!IsImagePanel(content)) return;
        FieldInfo? textField = content.GetType().GetField("textMeta",
            BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
        if (textField?.GetValue(content) is not DependencyObject textMeta) return;
        System.Windows.Media.Color panelColor = dark
            ? System.Windows.Media.Color.FromArgb(20, 24, 24, 24)
            : System.Windows.Media.Color.FromArgb(230, 250, 250, 250);
        System.Windows.Media.Color textColor = dark
            ? System.Windows.Media.Colors.White
            : System.Windows.Media.Color.FromRgb(25, 25, 25);
        textMeta.GetType().GetProperty("Foreground")?.SetValue(textMeta,
            new System.Windows.Media.SolidColorBrush(textColor));
        textMeta.GetType().GetProperty("Background")?.SetValue(textMeta,
            new System.Windows.Media.SolidColorBrush(panelColor));
        DependencyObject? parent = textMeta;
        for (int level = 0; level < 5 && parent is not null; level++)
        {
            parent = System.Windows.Media.VisualTreeHelper.GetParent(parent);
            PropertyInfo? background = parent?.GetType().GetProperty("Background");
            if (background?.CanWrite == true)
            {
                background.SetValue(parent,
                    new System.Windows.Media.SolidColorBrush(panelColor));
                break;
            }
        }
    }

    private static void HideImagePanelActions(Control content)
    {
        if (!IsImagePanel(content)) return;
        Type type = content.GetType();
        object collapsed = Visibility.Collapsed;
        foreach (string propertyName in new[]
        {
            "CopyIconVisibility", "SaveAsVisibility", "ReverseColorVisibility",
            "MetaIconVisibility", "BackgroundVisibility"
        })
            type.GetProperty(propertyName)?.SetValue(content, collapsed);
    }

    private void ActivateImageAction(string? action)
    {
        if (!IsImagePanel(_window?.Context.ViewerContent as Control)
            || string.IsNullOrWhiteSpace(action)) return;
        Control? content = _window?.Context.ViewerContent as Control;
        if (content is null) return;
        _window!.Dispatcher.Invoke(() =>
        {
            string fieldName = action switch
            {
                "copy" => "buttonCopy",
                "info" => "buttonMeta",
                "background" => "buttonBackgroundColour",
                _ => string.Empty
            };
            if (fieldName.Length == 0) return;
            Type type = content.GetType();
            if (action == "info")
                type.GetProperty("MetaIconVisibility")?.SetValue(content, Visibility.Visible);
            FieldInfo? field = type.GetField(fieldName,
                BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
            if (field?.GetValue(content) is not Button button) return;
            if (action == "info")
                ThemeImageMetadata(content, _dark);
            button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            if (action == "info")
                _window.Dispatcher.BeginInvoke(new Action(() =>
                    type.GetProperty("MetaIconVisibility")?.SetValue(content, Visibility.Collapsed)),
                    System.Windows.Threading.DispatcherPriority.ContextIdle);
        });
    }

    private void DetachImageZoom()
    {
        if (_imageZoomPanel is INotifyPropertyChanged notifier && _imageZoomHandler is not null)
            notifier.PropertyChanged -= _imageZoomHandler;
        _imageZoomPanel = null;
        _imageZoomHandler = null;
    }

    private void ApplyImageZoom(int percent)
    {
        if (_imageZoomPanel is not { } panel || !ReferenceEquals(_window?.Context.ViewerContent, panel)) return;
        Type type = panel.GetType();
        double factor = Math.Min(8d, Math.Max(0.1d, percent / 100d));
        type.GetProperty("MinZoomFactor")?.SetValue(panel, 0.1d);
        type.GetProperty("MaxZoomFactor")?.SetValue(panel, 8d);
        type.GetProperty("ShowZoomLevelInfo")?.SetValue(panel, false);
        type.GetField("_zoomFactor", BindingFlags.Instance | BindingFlags.NonPublic)?.SetValue(panel, factor);
        type.GetMethod("Zoom", [typeof(double), typeof(bool), typeof(bool)])?.Invoke(panel, [factor, true, false]);
        if (panel.FindName("viewPanel") is ScrollViewer viewPanel
            && panel.FindName("viewPanelImage") is FrameworkElement image
            && image.GetType().GetProperty("Source")?.GetValue(image) is BitmapSource source)
        {
            viewPanel.ScrollToHorizontalOffset(0);
            viewPanel.ScrollToVerticalOffset(0);
            viewPanel.UpdateLayout();
            Vector center = image.TranslatePoint(new Point(source.Width / 2, source.Height / 2), viewPanel)
                - new Point(viewPanel.ActualWidth / 2, viewPanel.ActualHeight / 2);
            viewPanel.ScrollToHorizontalOffset(center.X);
            viewPanel.ScrollToVerticalOffset(center.Y);
        }
        _ = SendAsync(new() { Type = "ZoomChanged", RequestId = _openRequest,
            ZoomPercent = ZoomPercentFromFactor(factor) });
    }

    private static int ZoomPercentFromFactor(double factor) =>
        (int)Math.Min(800d, Math.Max(10d, Math.Round(factor * 100)));

    private void CleanupPlugin()
    {
        DetachMediaPlayback();
        DetachImageZoom();
        _appearance.Detach();
        if (_window is not null) _window.Context.ViewerContent = null;
        _plugin?.Cleanup();
        _plugin = null;
    }

    private static bool IsPluginInstaller(IViewer plugin) =>
        plugin.GetType().Namespace?.EndsWith("PluginInstaller", StringComparison.Ordinal) == true;

    private void ResetPreview()
    {
        _resetting = true;
        try
        {
            CleanupPlugin();
            _keyboard?.Dispose();
            _keyboard = null;
            _window?.Close();
            _window = null;
            MainWindow = null;
            _path = null;
            _renderedPath = null;
            _owner = IntPtr.Zero;
        }
        finally { _resetting = false; }
    }

    private async Task<ViewerHostMessage> DescribeAsync(ViewerHostMessage request)
    {
        var result = new ViewerHostMessage
        {
            Type = "Inspected", RequestId = request.RequestId, Path = _path, Renderer = _plugin?.GetType().FullName,
            WindowHandle = _window?.NativeHandle.ToInt64() ?? 0, ApplicationType = GetType().FullName,
            Background = (_window?.Background as SolidColorBrush)?.Color.ToString(),
            Foreground = (_window?.Foreground as SolidColorBrush)?.Color.ToString(),
            ContentBackground = ((_window?.Context.ViewerContent as Control)?.Background as SolidColorBrush)?.Color.ToString(),
            Theme = _window?.Context.Theme.ToString(),
            IsBusy = _window?.Context.IsBusy ?? false,
            ResizeNotifications = _resizeNotifications,
        };
        if (_window is null) return result;
        if (_mediaElement is { } media)
        {
            Type type = media.GetType();
            result.MediaLoadedBehavior = type.GetProperty("LoadedBehavior")?.GetValue(media)?.ToString();
            result.MediaUnloadedBehavior = type.GetProperty("UnloadedBehavior")?.GetValue(media)?.ToString();
            result.MediaPositionTicks = Convert.ToInt64(type.GetProperty("MediaPosition")?.GetValue(media) ?? 0L);
            result.MediaOpenedCount = _mediaOpenedCount;
            result.MediaIsPlaying = type.GetProperty("IsPlaying")?.GetValue(media) is true;
        }
        DependencyObject[] visual = Descendants(_window).ToArray();
        result.TableCellForegrounds = visual.OfType<DataGridCell>()
            .Where(cell => !cell.IsSelected && cell.IsVisible)
            .SelectMany(cell => Descendants(cell).OfType<TextBlock>())
            .Where(text => !string.IsNullOrEmpty(text.Text))
            .Select(text => (text.Foreground as SolidColorBrush)?.Color.ToString())
            .OfType<string>().Distinct().ToArray();
        object? web = visual.FirstOrDefault(item => item.GetType().Name == "WebView2");
        object? core = web?.GetType().GetProperty("CoreWebView2")?.GetValue(web);
        if (core is not null)
        {
            result.BrowserTheme = (core as CoreWebView2)?.Profile.PreferredColorScheme.ToString();
            MethodInfo? execute = core.GetType().GetMethod("ExecuteScriptAsync", [typeof(string)]);
            const string describeDocument = """
                JSON.stringify({
                  text:document.body.innerText,
                  headings:document.querySelectorAll('h1,h2,h3').length,
                  tables:document.querySelectorAll('table').length,
                  cells:Array.from(document.querySelectorAll('#preview tr'),r=>r.children.length),
                  background:getComputedStyle(document.body).backgroundColor,
                  dark:matchMedia('(prefers-color-scheme: dark)').matches,
                  scrollY:window.scrollY,
                  headingPositions:Array.from(document.querySelectorAll('#preview h1,#preview h2,#preview h3'),h=>({id:h.id,top:h.getBoundingClientRect().top})),
                  links:Array.from(document.querySelectorAll('#preview a'),a=>({text:a.textContent,href:a.href,title:a.title})),
                  images:Array.from(document.querySelectorAll('#preview img'),i=>({src:i.src,loaded:i.complete&&i.naturalWidth>0}))
                })
                """;
            if (execute?.Invoke(core, [describeDocument]) is Task<string> text)
                result.DocumentText = await text;
            if (request.CapturePath is not null)
            {
                MethodInfo capture = core.GetType().GetMethod("CapturePreviewAsync")!;
                using var stream = File.Create(request.CapturePath);
                await (Task)capture.Invoke(core, [Enum.ToObject(capture.GetParameters()[0].ParameterType, 0), stream])!;
            }
        }
        else
        {
            result.DocumentText = string.Join(Environment.NewLine, visual.OfType<TextBlock>().Select(text => text.Text));
            object? editor = visual.FirstOrDefault(item => item.GetType().FullName is
                "QuickLook.Plugin.TextViewer.TextViewerPanel" or "ICSharpCode.AvalonEdit.TextEditor");
            if (editor?.GetType().GetProperty("Text")?.GetValue(editor) is string sourceText)
                result.DocumentText = sourceText;
            object? pdf = visual.FirstOrDefault(item => item.GetType().Name == "PdfViewerControl");
            if ((pdf as FrameworkElement)?.FindName("pagePanel") is FrameworkElement page)
            {
                result.DocumentViewportWidth = page.ActualWidth;
                if (page.GetType().GetProperty("Source")?.GetValue(page) is BitmapSource source)
                {
                    result.DocumentPageWidth = source.Width;
                    result.DocumentPixelWidth = source.PixelWidth;
                }
            }
            object? wrapper = pdf?.GetType().GetProperty("PdfDocumentWrapper")?.GetValue(pdf);
            object? document = wrapper?.GetType().GetProperty("PdfDocument")?.GetValue(wrapper);
            if (document is not null)
            {
                int pages = (int)document.GetType().GetProperty("PageCount")!.GetValue(document);
                MethodInfo? text = document.GetType().GetMethod("GetPdfText", [typeof(int)]);
                if (text is not null)
                    result.DocumentText = string.Join(Environment.NewLine, Enumerable.Range(0, Math.Min(pages, 5)).Select(page => (string)text.Invoke(document, [page])));
            }
            if (request.CapturePath is not null)
            {
                var bitmap = new RenderTargetBitmap(Math.Max(1, (int)_window.ActualWidth), Math.Max(1, (int)_window.ActualHeight), 96, 96, PixelFormats.Pbgra32);
                bitmap.Render(_window);
                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(bitmap));
                using var stream = File.Create(request.CapturePath);
                encoder.Save(stream);
            }
        }
        return result;
    }

    private static IEnumerable<DependencyObject> Descendants(DependencyObject parent)
    {
        yield return parent;
        for (int index = 0; index < VisualTreeHelper.GetChildrenCount(parent); index++)
            foreach (DependencyObject child in Descendants(VisualTreeHelper.GetChild(parent, index))) yield return child;
    }

    private async Task SendAsync(ViewerHostMessage message)
    {
        if (_writer is null) return;
        try
        {
            await _writeGate.WaitAsync();
            try { await _writer.WriteLineAsync(_json.Serialize(message)); }
            finally { _writeGate.Release(); }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        { Program.Trace(log, "Preview pipe closed: " + ex.Message); }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _closing = true;
        _lifetime.Cancel();
        _keyboard?.Dispose();
        CleanupPlugin();
        _appearance.WebDocumentReady -= WebDocumentReady;
        _pipe?.Dispose();
        base.OnExit(e);
    }
}
