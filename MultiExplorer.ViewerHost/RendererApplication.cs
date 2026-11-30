// GPL-3.0-or-later. Uses QuickLook plug-ins without starting the QuickLook application.
using System.IO.Pipes;
using System.Reflection;
using System.Text;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.ComponentModel;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using QuickLook.Common.Plugin;

namespace MultiExplorer.ViewerHost;

internal sealed class RendererApplication(string pipeName, string log) : Application
{
    private readonly JavaScriptSerializer _json = new();
    private readonly SemaphoreSlim _writeGate = new(1, 1);
    private readonly CancellationTokenSource _lifetime = new();
    private readonly List<IViewer> _plugins = [];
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
    private Control? _contentSurface;
    private DependencyPropertyDescriptor? _backgroundDescriptor;
    private DependencyPropertyDescriptor? _foregroundDescriptor;
    private bool _applyingAppearance;
    private WebView2? _webView;
    private FrameworkElement? _mediaElement;
    private EventInfo? _mediaOpenedEvent;
    private RoutedEventHandler? _mediaOpenedHandler;
    private int _mediaOpenedCount;
    private bool _offscreenMedia;
    private int _resizeNotifications;

    internal void InitializeRendererResources()
    {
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
                File.AppendAllText(log, error.Exception + Environment.NewLine);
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
            File.AppendAllText(log, ex + Environment.NewLine);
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

    private void LoadPlugins(IEnumerable<string> names)
    {
        foreach (string name in names)
        {
            if (!_pluginFiles.TryGetValue(name, out string? file) || !_loadedPluginFiles.Add(file)) continue;
            try
            {
                Program.Trace(log, "Loading plug-in " + Path.GetFileName(file) + ".");
                Assembly assembly = Assembly.LoadFrom(file);
                // The bundled contract declares one Plugin entry point per
                // assembly. Enumerating every exported helper type eagerly
                // loads unrelated native/graphics dependencies before any preview.
                Type? entryPoint = assembly.GetType(Path.GetFileNameWithoutExtension(file) + ".Plugin",
                    throwOnError: false, ignoreCase: false);
                if (entryPoint is null || entryPoint.IsAbstract || !typeof(IViewer).IsAssignableFrom(entryPoint))
                    throw new TypeLoadException("The bundled plug-in has no supported Plugin entry point: " + file);
                var plugin = (IViewer)Activator.CreateInstance(entryPoint)!;
                if (!IsPluginInstaller(plugin)) plugin.Init();
                _plugins.Add(plugin);
                Program.Trace(log, "Plug-in ready: " + entryPoint.FullName + ".");
            }
            catch (Exception ex)
            {
                // A third-party format boundary must not disable unrelated previews.
                Program.Trace(log, "Could not load plug-in " + Path.GetFileName(file) + ": " + ex);
            }
        }
        _plugins.Sort((first, second) => second.Priority.CompareTo(first.Priority));
    }

    private IViewer? SelectPlugin(string path)
    {
        // Hints come from the pinned format catalogue. CanHandle remains the
        // authority, and ambiguous or unknown formats retain full discovery.
        var candidates = new HashSet<string>(ViewerPluginHints.FindCandidates(path), StringComparer.OrdinalIgnoreCase);
        LoadPlugins(candidates);
        IViewer? preferred = _plugins.FirstOrDefault(plugin => candidates.Contains(plugin.GetType().Namespace!) && CanHandle(plugin, path));
        if (preferred is not null) return preferred;
        LoadPlugins(_pluginFiles.Keys);
        if (_plugins.Count == 0)
            throw new IOException("No bundled preview plug-ins could be loaded. See the renderer log for details.");
        return _plugins.FirstOrDefault(plugin => CanHandle(plugin, path));
    }

    private bool CanHandle(IViewer plugin, string path)
    {
        if (IsPluginInstaller(plugin)) return false;
        try { return plugin.CanHandle(path); }
        catch (Exception ex)
        {
            Program.Trace(log, plugin.GetType().Name + " declined preview: " + ex.Message);
            return false;
        }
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
                case "Theme": ApplyTheme(); break;
                case "Inspect": await SendAsync(await DescribeAsync(message)); break;
                case "ActivateLink": await ActivateLinkAsync(message); break;
                case "Close": _closing = true; Shutdown(); break;
            }
        }
        catch (Exception ex)
        {
            File.AppendAllText(log, ex + Environment.NewLine);
            await SendAsync(new() { Type = "Error", RequestId = message.RequestId, Error = ex.GetBaseException().Message });
        }
    }

    private async Task OpenAsync(ViewerHostMessage message)
    {
        if (string.IsNullOrWhiteSpace(message.Path)) throw new ArgumentException("A preview path is required.");
        bool exists = await Task.Run(() => File.Exists(message.Path) || Directory.Exists(message.Path), _lifetime.Token);
        if (!exists) throw new FileNotFoundException("The selected file is no longer available.", message.Path);
        if (message.ParentHandle == 0) throw new ArgumentException("A MultiExplorer preview surface is required.");
        _openRequest = message.RequestId;
        _owner = new IntPtr(message.OwnerHandle);
        _offscreenMedia = message.Offscreen;
        CleanupPlugin();
        if (_window is null)
        {
            var previewWindow = new PreviewContentWindow(new IntPtr(message.ParentHandle), message.Width, message.Height);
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
                    PrepareMediaPlayback(_window.Context.ViewerContent as Control);
                if (change.PropertyName is nameof(ContextObject.Title) or nameof(ContextObject.IsBusy))
                {
                    if (!_window.Context.IsBusy) ApplyContentAppearance();
                    string title = _window.Context.Title;
                    if (_path is not null && _renderedPath is not null && _path != _renderedPath)
                        title = title.Replace(Path.GetFileName(_renderedPath), Path.GetFileName(_path));
                    _ = SendAsync(new() { Type = "Status", RequestId = _openRequest,
                        Path = _path, DocumentText = title, IsBusy = _window.Context.IsBusy });
                }
            };
            _window.Show();
            _keyboard = new ViewerKeyboardHook(() => Dispatcher.BeginInvoke((Action)(() => _window?.Close())),
                () => _owner);
        }
        _window.Context.Reset();
        ApplyTheme();
        _path = message.SourcePath ?? message.Path;
        _renderedPath = message.Path;
        _fragment = message.Fragment;
        _plugin = SelectPlugin(message.Path!); // Validated above; net462 lacks nullable flow annotations.
        if (_plugin is null)
        {
            _window.Context.ViewerContent = new TextBlock { Text = "A rendered preview is not available for this file type.", Margin = new Thickness(24), TextWrapping = TextWrapping.Wrap };
            _window.Context.IsBusy = false;
        }
        else
        {
            if (_plugin.GetType().Namespace?.EndsWith("VideoViewer", StringComparison.Ordinal) == true)
                Assembly.LoadFrom(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "QuickLook.exe"));
            _window.Context.IsBusy = true;
            _plugin.Prepare(message.Path, _window.Context);
            _plugin.View(message.Path, _window.Context);
            if (_offscreenMedia && _mediaElement is { } media)
                media.GetType().GetProperty("Volume")?.SetValue(media, 0d);
            ApplyContentAppearance();
        }
        _window.ResizeViewport(message.Width, message.Height);
        await Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.ContextIdle);
        if (_path != _renderedPath && _window.Context.ViewerContent is Control document
            && _plugin?.GetType().Namespace?.EndsWith("PDFViewer", StringComparison.Ordinal) == true)
            await FitOfficeDocumentWidthAsync(document, message.RequestId);
        await SendAsync(new()
        {
            Type = "Opened", RequestId = message.RequestId, Path = _path, SourcePath = _renderedPath,
            Renderer = _plugin?.GetType().FullName ?? "MultiExplorer.FileInformation",
            IsBusy = _window.Context.IsBusy,
            WindowHandle = _window.NativeHandle.ToInt64(), ApplicationType = GetType().FullName,
        });
        Program.Trace(log, "Rendered inside MultiExplorer: " + message.Path);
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
    private void ApplyTheme()
    {
        Type? theme = Assembly.Load("Wpf.Ui.Violeta").GetType("Wpf.Ui.Violeta.Appearance.ThemeManager");
        MethodInfo? apply = theme?.GetMethods(BindingFlags.Static | BindingFlags.Public).FirstOrDefault(method => method.Name == "Apply"
            && method.GetParameters().Length > 0 && method.GetParameters()[0].ParameterType.IsEnum);
        if (apply is not null)
        {
            ParameterInfo[] parameters = apply.GetParameters();
            object?[] arguments = new object?[parameters.Length];
            arguments[0] = Enum.Parse(parameters[0].ParameterType, "Light");
            for (int index = 1; index < parameters.Length; index++) arguments[index] = parameters[index].HasDefaultValue ? parameters[index].DefaultValue : Type.Missing;
            apply.Invoke(null, arguments);
        }
        _window?.ApplyTheme();
        ApplyContentAppearance();
    }

    private void ApplyContentAppearance()
    {
        if (_applyingAppearance || _window?.Context.ViewerContent is not Control control) return;
        if (!ReferenceEquals(_contentSurface, control))
        {
            DetachContentAppearance();
            _contentSurface = control;
            _backgroundDescriptor = DependencyPropertyDescriptor.FromProperty(Control.BackgroundProperty, control.GetType());
            _foregroundDescriptor = DependencyPropertyDescriptor.FromProperty(Control.ForegroundProperty, control.GetType());
            _backgroundDescriptor?.AddValueChanged(control, ContentAppearanceChanged);
            _foregroundDescriptor?.AddValueChanged(control, ContentAppearanceChanged);
            control.Loaded += ContentLoaded;
        }
        _applyingAppearance = true;
        try
        {
            control.Background = _window.Background;
            control.Foreground = _window.Foreground;
        }
        finally { _applyingAppearance = false; }
        ConfigureWebContent(control);
    }

    private void ContentAppearanceChanged(object? sender, EventArgs e) => ApplyContentAppearance();
    private void ContentLoaded(object? sender, RoutedEventArgs e) => ApplyContentAppearance();

    private void ConfigureWebContent(Control content)
    {
        WebView2? web = (content as ContentControl)?.Content as WebView2
            ?? Descendants(content).OfType<WebView2>().FirstOrDefault();
        if (web is null) return;
        if (!ReferenceEquals(_webView, web))
        {
            DetachWebContent();
            _webView = web;
            web.CoreWebView2InitializationCompleted += WebInitializationCompleted;
            web.NavigationCompleted += WebNavigationCompleted;
        }
        ApplyWebPalette();
    }

    private void ApplyWebPalette()
    {
        if (_webView is null) return;
        _webView.DefaultBackgroundColor = System.Drawing.Color.FromArgb(250, 250, 250);
        if (_webView.CoreWebView2 is { } core)
            core.Profile.PreferredColorScheme = CoreWebView2PreferredColorScheme.Light;
    }

    private void WebInitializationCompleted(object? sender, CoreWebView2InitializationCompletedEventArgs e)
    {
        try { if (e.IsSuccess) ApplyWebPalette(); }
        catch (Exception ex) { Program.Trace(log, "Could not apply browser preview colors: " + ex); }
    }

    private async void WebNavigationCompleted(object? sender, CoreWebView2NavigationCompletedEventArgs e)
    {
        try
        {
            ApplyWebPalette();
            if (_webView?.CoreWebView2 is { } core && _plugin?.GetType().Namespace?.EndsWith("MarkdownViewer", StringComparison.Ordinal) == true)
                await core.ExecuteScriptAsync("""
                    (() => {
                      let style = document.getElementById('multiexplorer-viewer-colors');
                      if (!style) {
                        style = document.createElement('style');
                        style.id = 'multiexplorer-viewer-colors';
                        document.head.appendChild(style);
                      }
                      style.textContent = 'html,body.markdown-body{color-scheme:light;background-color:#fafafa!important;--bgColor-default:#fafafa;}';
                    })();
                    """);
            if (_webView?.CoreWebView2 is { } browser && !string.IsNullOrEmpty(_fragment))
                await browser.ExecuteScriptAsync("document.getElementById(decodeURIComponent(" + _json.Serialize(_fragment) + "))?.scrollIntoView()");
        }
        catch (Exception ex) { Program.Trace(log, "Could not apply web document preview colors: " + ex); }
    }

    private void DetachWebContent()
    {
        if (_webView is not null)
        {
            _webView.CoreWebView2InitializationCompleted -= WebInitializationCompleted;
            _webView.NavigationCompleted -= WebNavigationCompleted;
        }
        _webView = null;
    }

    private async Task ActivateLinkAsync(ViewerHostMessage message)
    {
        if (_webView?.CoreWebView2 is not { } browser)
            throw new InvalidOperationException("The preview does not contain a web document.");
        string text = _json.Serialize(message.LinkText);
        string result = await browser.ExecuteScriptAsync("(() => { const link = Array.from(document.querySelectorAll('a[href]')).find(a => a.textContent.trim() === "
            + text + "); if (!link) return false; link.click(); return true; })()");
        if (result != "true") throw new InvalidOperationException("The requested preview link was not found.");
        await SendAsync(new() { Type = "LinkActivated", RequestId = message.RequestId });
    }

    private void DetachContentAppearance()
    {
        if (_contentSurface is not null)
        {
            _backgroundDescriptor?.RemoveValueChanged(_contentSurface, ContentAppearanceChanged);
            _foregroundDescriptor?.RemoveValueChanged(_contentSurface, ContentAppearanceChanged);
            _contentSurface.Loaded -= ContentLoaded;
        }
        _contentSurface = null;
        _backgroundDescriptor = null;
        _foregroundDescriptor = null;
    }

    private void CleanupPlugin()
    {
        DetachMediaPlayback();
        DetachWebContent();
        DetachContentAppearance();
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
        _pipe?.Dispose();
        base.OnExit(e);
    }
}
