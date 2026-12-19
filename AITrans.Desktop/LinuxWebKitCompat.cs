using System;
using System.Collections;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;

namespace AITrans.Desktop;

/// <summary>
/// Makes the Linux WebView backend (WebView.Avalonia → GtkSharp/WebkitGtkSharp 3.24) work on
/// current distributions. GtkSharp hard-codes <c>libwebkit2gtk-4.0.so.37</c> (the libsoup2 build),
/// which Fedora 40+ and other recent distros no longer ship; they only ship
/// <c>libwebkit2gtk-4.1.so.0</c> (the libsoup3 build). The two have the same GTK3 C API apart
/// from the libsoup types, which the WebView backend does not touch, so the 4.1 library can be
/// used in its place. Must run before any WebView/GTK type is touched.
/// </summary>
internal static class LinuxWebKitCompat
{
    private const string WebKit40 = "libwebkit2gtk-4.0.so.37";
    private const string WebKit41 = "libwebkit2gtk-4.1.so.0";

    // Every GtkSharp-based assembly carries its own internal copy of the GLibrary loader table.
    private static readonly string[] GtkSharpAssemblies =
    [
        "GLibSharp", "GioSharp", "AtkSharp", "CairoSharp", "PangoSharp",
        "GdkSharp", "GtkSharp", "WebkitGtkSharp", "Linux.WebView.Core",
    ];

    public static void Apply()
    {
        if (!OperatingSystem.IsLinux())
            return;

        // The WebView is embedded into Avalonia's window through X11 (gdk_x11_* calls); Avalonia
        // itself runs on X11/XWayland, so GTK must not pick its native Wayland backend.
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("GDK_BACKEND")))
            Environment.SetEnvironmentVariable("GDK_BACKEND", "x11");

        if (NativeLibrary.TryLoad(WebKit40, out var h40))
        {
            NativeLibrary.Free(h40);
            return; // the original library is available — nothing to redirect
        }

        if (!NativeLibrary.TryLoad(WebKit41, out var h41))
        {
            Trace.WriteLine($"[LinuxWebKitCompat] Neither {WebKit40} nor {WebKit41} found; WYSIWYG editor unavailable.");
            return;
        }
        NativeLibrary.Free(h41);

        foreach (var name in GtkSharpAssemblies)
        {
            try
            {
                var table = Assembly.Load(name).GetType("GLibrary")
                    ?.GetField("_libraryDefinitions", BindingFlags.Static | BindingFlags.NonPublic)
                    ?.GetValue(null) as IDictionary;
                if (table is null)
                    continue;

                foreach (var key in table.Keys)
                {
                    if (key?.ToString() != "Webkit" || table[key] is not string[] names)
                        continue;
                    // Index 1 is the Linux entry GtkSharp tries first.
                    table[key] = Array.ConvertAll(names, n => n == WebKit40 ? WebKit41 : n);
                    break;
                }
            }
            catch (Exception ex)
            {
                Trace.WriteLine($"[LinuxWebKitCompat] Could not patch {name}: {ex.Message}");
            }
        }
    }
}
