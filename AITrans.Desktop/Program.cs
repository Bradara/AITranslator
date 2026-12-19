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
        LinuxWebKitCompat.Apply();
        AvaloniaWebViewBuilder.Initialize(default);
        WysiwygEditorProvider.Factory = () => new WysiwygMarkdownEditorControl();

        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    // Avalonia configuration, don't remove; also used by visual designer.
    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTraceFiltered()
            .UseDesktopWebView();
}
