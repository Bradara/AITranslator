using System;
using System.Text;
using Avalonia;
using AvaloniaWebView;
using Avalonia.WebView.Desktop;
using AITrans.Desktop.Wysiwyg;
using AITrans.Services;

namespace AITrans.Desktop;

sealed class Program
{
    // Initialization code. Don't use any Avalonia, third-party APIs or any
    // SynchronizationContext-reliant code before AppMain is called: things aren't initialized
    // yet and stuff might break.
    [STAThread]
    public static void Main(string[] args)
    {
        // Enable non-UTF-8 encodings (windows-1251, iso-8859-1, etc.)
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

        // WYSIWYG markdown editor support (Desktop only) — must run before the Avalonia app
        // starts so the first WebView control created can resolve its platform backend.
        if (IsWysiwygSupported)
        {
            AvaloniaWebViewBuilder.Initialize(default);
            WysiwygEditorProvider.Factory = () => new WysiwygMarkdownEditorControl();
        }

        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    // Avalonia configuration, don't remove; also used by visual designer.
    public static AppBuilder BuildAvaloniaApp()
    {
        var builder = AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTraceFiltered();
        return IsWysiwygSupported ? builder.UseDesktopWebView() : builder;
    }

    // WebView.Avalonia's Linux backend (GTK + WebKitGTK) only works for Blazor pages: ExecuteScriptAsync
    // does not run scripts (it posts them to a Blazor-only callback and returns ""), page messages are
    // only wired up for Blazor, and its navigation callback blocks the GTK thread, so the editor froze
    // the app. It also loads WebKit, whose exit-time cleanup aborts the process. On Linux the Preview
    // tab therefore offers the Rendered and raw-editor modes only (the WYSIWYG button hides itself).
    private static bool IsWysiwygSupported => !OperatingSystem.IsLinux();
}
