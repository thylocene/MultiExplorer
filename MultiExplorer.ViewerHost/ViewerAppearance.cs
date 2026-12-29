// GPL-3.0-or-later. Keeps appearance ownership inside the existing private renderer.
using System.Collections;
using System.ComponentModel;
using System.Reflection;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using QuickLook.Common.Plugin;

namespace MultiExplorer.ViewerHost;

/// <summary>Owns the current preview's color rules and appearance subscriptions.</summary>
internal sealed class ViewerAppearance(Action<string> trace)
{
    private readonly Action<string> _trace = trace ?? throw new ArgumentNullException(nameof(trace));
    private readonly JavaScriptSerializer _json = new();
    private PreviewContentWindow? _window;
    private string? _sourcePath;
    private bool _generatedMarkdown;
    private bool _dark;
    private bool? _themeApplied;
    private Control? _contentSurface;
    private DependencyPropertyDescriptor? _backgroundDescriptor;
    private DependencyPropertyDescriptor? _foregroundDescriptor;
    private bool _applyingAppearance;
    private WebView2? _webView;
    private EventHandler<CoreWebView2InitializationCompletedEventArgs>? _webInitialized;
    private EventHandler<CoreWebView2NavigationCompletedEventArgs>? _webNavigated;
    private int _generation;

    internal event EventHandler? WebDocumentReady;

    internal void Attach(PreviewContentWindow window, IViewer? plugin, string sourcePath)
    {
        // The private renderer targets net462, which has no ThrowIfNull helper.
        if (window is null) throw new ArgumentNullException(nameof(window));
        if (sourcePath is null) throw new ArgumentNullException(nameof(sourcePath));
        window.Dispatcher.VerifyAccess();
        Detach();
        _window = window;
        _sourcePath = sourcePath;
        _generatedMarkdown = plugin?.GetType().Namespace?.EndsWith("MarkdownViewer", StringComparison.Ordinal) == true;
        window.Context.PropertyChanged += ContextChanged;
        window.ApplyTheme(_dark);
        ApplyContentAppearance();
    }

    internal async Task ApplyThemeAsync(bool dark, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        _window?.Dispatcher.VerifyAccess();
        _dark = dark;
        if (_themeApplied != dark)
        {
            Type? theme = Assembly.Load("Wpf.Ui.Violeta").GetType("Wpf.Ui.Violeta.Appearance.ThemeManager");
            MethodInfo? apply = theme?.GetMethods(BindingFlags.Static | BindingFlags.Public).FirstOrDefault(method => method.Name == "Apply"
                && method.GetParameters().Length > 0 && method.GetParameters()[0].ParameterType.IsEnum);
            if (apply is not null)
            {
                ParameterInfo[] parameters = apply.GetParameters();
                object?[] arguments = new object?[parameters.Length];
                arguments[0] = Enum.Parse(parameters[0].ParameterType, dark ? "Dark" : "Light");
                for (int index = 1; index < parameters.Length; index++)
                    arguments[index] = parameters[index].HasDefaultValue ? parameters[index].DefaultValue : Type.Missing;
                apply.Invoke(null, arguments);
            }
            _themeApplied = dark;
        }
        _window?.ApplyTheme(dark);
        ApplyContentAppearance();
        await ApplyWebDocumentPaletteAsync(cancellationToken);
    }

    internal void Detach()
    {
        _window?.Dispatcher.VerifyAccess();
        _generation++;
        if (_window is not null) _window.Context.PropertyChanged -= ContextChanged;
        DetachWebContent();
        DetachContentAppearance();
        _window = null;
        _sourcePath = null;
        _generatedMarkdown = false;
    }

    private void ContextChanged(object? sender, PropertyChangedEventArgs change)
    {
        try
        {
            if (_window is not { } window || !ReferenceEquals(sender, window.Context)) return;
            if (change.PropertyName == nameof(ContextObject.Theme)
                && window.Context.Theme != (_dark ? Themes.Dark : Themes.Light))
                window.ApplyTheme(_dark);
            if (change.PropertyName == nameof(ContextObject.ViewerContent)
                || (change.PropertyName is nameof(ContextObject.Title) or nameof(ContextObject.IsBusy)
                    && !window.Context.IsBusy))
                ApplyContentAppearance();
        }
        catch (Exception error) { _trace("Could not update preview appearance: " + error); }
    }

    private void ApplyContentAppearance()
    {
        if (_applyingAppearance) return;
        if (_window?.Context.ViewerContent is not Control control)
        {
            DetachWebContent();
            DetachContentAppearance();
            return;
        }
        try
        {
            if (!ReferenceEquals(_contentSurface, control))
            {
                DetachWebContent();
                DetachContentAppearance();
                _contentSurface = control;
                _backgroundDescriptor = DependencyPropertyDescriptor.FromProperty(Control.BackgroundProperty, control.GetType());
                _foregroundDescriptor = DependencyPropertyDescriptor.FromProperty(Control.ForegroundProperty, control.GetType());
                _backgroundDescriptor?.AddValueChanged(control, ContentAppearanceChanged);
                _foregroundDescriptor?.AddValueChanged(control, ContentAppearanceChanged);
                control.Loaded += ContentLoaded;
            }
            string? ns = control.GetType().Namespace;
            bool isTextEditor = ns is not null && ns.IndexOf("QuickLook.Plugin.TextViewer", StringComparison.Ordinal) >= 0
                && control.GetType().GetProperty("SyntaxHighlighting") is not null;
            bool authoredRichText = string.Equals(Path.GetExtension(_sourcePath), ".rtf", StringComparison.OrdinalIgnoreCase);
            _applyingAppearance = true;
            try
            {
                control.Background = authoredRichText ? Brushes.WhiteSmoke : _window.Background;
                control.Foreground = authoredRichText ? Brushes.Black : _window.Foreground;
                // Delimited tables use this legacy resource instead of inheriting
                // the content foreground. Scope it to the grid so its selection
                // styles and the plug-in's other controls retain their own rules.
                if (ns == "QuickLook.Plugin.CsvViewer" && control.FindName("dataGrid") is DataGrid table)
                    table.Resources["WindowTextForeground"] = control.Foreground;
                if (isTextEditor) ApplyTextSyntaxPalette(control);
            }
            finally { _applyingAppearance = false; }
            ConfigureWebContent(control);
        }
        catch (Exception error) { _trace("Could not apply content appearance: " + error); }
    }

    private void ContentAppearanceChanged(object? sender, EventArgs e)
    {
        if (ReferenceEquals(sender, _contentSurface)) ApplyContentAppearance();
    }

    private void ContentLoaded(object? sender, RoutedEventArgs e)
    {
        if (ReferenceEquals(sender, _contentSurface)) ApplyContentAppearance();
    }

    private void ApplyTextSyntaxPalette(Control editor)
    {
        Type editorType = editor.GetType();
        editorType.GetProperty("LineNumbersForeground")?.SetValue(editor,
            new SolidColorBrush(_dark ? Color.FromRgb(165, 176, 191) : Color.FromRgb(110, 110, 110)));
        PropertyInfo? syntaxProperty = editorType.GetProperty("SyntaxHighlighting");
        object? previous = syntaxProperty?.GetValue(editor);
        // Keep the plug-in's no-highlighting limit for large files.
        if (previous is null) return;
        Type? themes = editorType.Assembly.GetType("QuickLook.Plugin.TextViewer.Themes.HighlightingThemeManager");
        object? manager = themes?.GetProperty(_dark ? "Dark" : "Light", BindingFlags.Public | BindingFlags.Static)?.GetValue(null);
        if (manager is null) return;
        string? name = previous.GetType().GetProperty("Name")?.GetValue(previous) as string;
        object? replacement = name is null ? null : manager.GetType().GetMethod("GetDefinition", [typeof(string)])?.Invoke(manager, [name]);
        replacement ??= manager.GetType().GetMethod("GetDefinitionByExtension", [typeof(string)])?.Invoke(manager, [Path.GetExtension(_sourcePath ?? string.Empty)]);
        if (replacement is null || ReferenceEquals(previous, replacement)) return;
        object? area = editorType.GetProperty("TextArea")?.GetValue(editor);
        object? view = area?.GetType().GetProperty("TextView")?.GetValue(area);
        if (view?.GetType().GetProperty("LineTransformers")?.GetValue(view) is IList transformers)
        {
            foreach (object definition in new[] { previous, replacement })
            {
                PropertyInfo? property = definition.GetType().GetProperty("LineTransformers")
                    ?? definition.GetType().GetInterfaces().Select(type => type.GetProperty("LineTransformers")).FirstOrDefault(value => value is not null);
                if (property?.GetValue(definition) is not IEnumerable entries) continue;
                foreach (object transformer in entries)
                    if (ReferenceEquals(definition, previous)) transformers.Remove(transformer);
                    else if (!transformers.Contains(transformer)) transformers.Add(transformer);
            }
        }
        syntaxProperty!.SetValue(editor, replacement);
    }

    private void ConfigureWebContent(Control content)
    {
        WebView2? web = FindBrowser(content);
        if (!ReferenceEquals(_webView, web))
        {
            DetachWebContent();
            _webView = web;
            if (web is not null)
            {
                // Bind callbacks to their registered browser rather than relying
                // on event sender identity when rejecting an old preview's event.
                _webInitialized = (_, e) => WebInitializationCompleted(web, e);
                _webNavigated = (_, e) => WebNavigationCompleted(web, e);
                web.CoreWebView2InitializationCompleted += _webInitialized;
                web.NavigationCompleted += _webNavigated;
            }
        }
        ApplyWebPalette();
    }

    private static WebView2? FindBrowser(DependencyObject content)
    {
        if (content is WebView2 web) return web;
        if (content is ContentControl { Content: WebView2 browser }) return browser;
        for (int index = 0; index < VisualTreeHelper.GetChildrenCount(content); index++)
            if (FindBrowser(VisualTreeHelper.GetChild(content, index)) is { } child) return child;
        return null;
    }

    private void ApplyWebPalette()
    {
        if (_webView is null) return;
        _webView.DefaultBackgroundColor = _dark ? System.Drawing.Color.FromArgb(30, 35, 43) : System.Drawing.Color.FromArgb(250, 250, 250);
        if (_webView.CoreWebView2 is { } core)
            core.Profile.PreferredColorScheme = _dark ? CoreWebView2PreferredColorScheme.Dark : CoreWebView2PreferredColorScheme.Light;
    }

    private async Task ApplyWebDocumentPaletteAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ApplyWebPalette();
        if (_webView?.CoreWebView2 is not { } core || !_generatedMarkdown) return;
        string colors = _dark
            ? "html,body.markdown-body{color-scheme:dark;background-color:#1e232b!important;color:#e7ecf3!important;--bgColor-default:#1e232b;--bgColor-muted:#282f39;--fgColor-default:#e7ecf3;--fgColor-muted:#a5b0bf;--borderColor-default:#363e49;--fgColor-accent:#75b9ed;}"
            : "html,body.markdown-body{color-scheme:light;background-color:#fafafa!important;color:#191919!important;--bgColor-default:#fafafa;--bgColor-muted:#f6f8fa;--fgColor-default:#191919;--fgColor-muted:#57606a;--borderColor-default:#d0d7de;--fgColor-accent:#0969da;}";
        await core.ExecuteScriptAsync("(() => { let style = document.getElementById('multiexplorer-viewer-colors'); if (!style) { style = document.createElement('style'); style.id = 'multiexplorer-viewer-colors'; document.head.appendChild(style); } style.textContent = "
            + _json.Serialize(colors) + "; })();");
    }

    private void WebInitializationCompleted(object? sender, CoreWebView2InitializationCompletedEventArgs e)
    {
        try { if (ReferenceEquals(sender, _webView) && e.IsSuccess) ApplyWebPalette(); }
        catch (Exception error) { _trace("Could not apply browser preview colors: " + error); }
    }

    private async void WebNavigationCompleted(object? sender, CoreWebView2NavigationCompletedEventArgs e)
    {
        try
        {
            if (!ReferenceEquals(sender, _webView)) return;
            int generation = _generation;
            await ApplyWebDocumentPaletteAsync();
            if (generation == _generation && ReferenceEquals(sender, _webView))
                WebDocumentReady?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception error) { _trace("Could not apply web document preview colors: " + error); }
    }

    private void DetachWebContent()
    {
        _generation++;
        if (_webView is not null)
        {
            _webView.CoreWebView2InitializationCompleted -= _webInitialized;
            _webView.NavigationCompleted -= _webNavigated;
        }
        _webView = null;
        _webInitialized = null;
        _webNavigated = null;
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
}
