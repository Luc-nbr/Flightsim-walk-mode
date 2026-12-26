using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Win32;

namespace WalkMode.App;

/// <summary>The colours of the window. It follows the light or dark app mode of Windows.</summary>
internal static class Theme
{
    // The yellow of floor path marking; the same colour marks clickspots in the sim.
    public static readonly Color SpotYellow = Color.FromRgb(0xF5, 0xB8, 0x00);

    private static readonly Dictionary<string, (string Light, string Dark)> Colours = new()
    {
        ["Ground"] = ("#F3F5F7", "#14181C"),
        ["Field"] = ("#FFFFFF", "#1E2429"),
        ["Line"] = ("#D5DCE2", "#2E363D"),
        ["Edge"] = ("#74828E", "#6C7984"),
        ["Ink"] = ("#13202B", "#E9EDF0"),
        ["Muted"] = ("#4C5B67", "#A9B4BD"),
        ["Accent"] = ("#0B5796", "#79B8EE"),
        ["OnAccent"] = ("#FFFFFF", "#0D1A25"),
        ["Warn"] = ("#A8321A", "#FF9C85"),
        ["Notice"] = ("#FFF0C2", "#3D3212"),
    };

    public static bool IsDark { get; private set; }

    public static void Apply(ResourceDictionary resources)
    {
        IsDark = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
            "AppsUseLightTheme", 1) is 0;
        foreach (var (name, (light, dark)) in Colours)
            resources[name] = Freeze((Color)ColorConverter.ConvertFromString(IsDark ? dark : light));
        resources["Spot"] = Freeze(SpotYellow);
    }

    public static Brush Brush(this FrameworkElement element, string name) => (Brush)element.FindResource(name);

    public static SolidColorBrush Freeze(Color colour)
    {
        var brush = new SolidColorBrush(colour);
        brush.Freeze();
        return brush;
    }

    public static void ApplyTitleBar(Window window)
    {
        const int useDarkMode = 20;
        int dark = IsDark ? 1 : 0;
        _ = DwmSetWindowAttribute(new WindowInteropHelper(window).EnsureHandle(), useDarkMode, ref dark, sizeof(int));
    }

    [DllImport("dwmapi")] private static extern int DwmSetWindowAttribute(nint window, int attribute, ref int value, int size);
}
