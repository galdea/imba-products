using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Win32;

namespace HallE.Windows.UI;

public enum AppTheme
{
    GrafitoDark,
    GrafitoLight,
    HighContrast
}

/// <summary>
/// Atlas visual palette (matching macOS AtlasStyle.swift) for Dark, Light, and Windows High Contrast.
/// Every brush is referenced via DynamicResource so swapping themes updates all open windows immediately.
/// </summary>
internal static class ThemeManager
{
    internal static readonly string[] BrushKeys =
    [
        "BackgroundBrush", "TopBarBrush", "PanelBrush", "FieldBrush", "PanelRaisedBrush", "PanelHoverBrush",
        "SelectedBrush", "MintBrush", "MintDarkBrush", "AccentTextBrush", "PaperBrush", "InkBrush",
        "TextBrush", "MutedTextBrush", "FaintTextBrush", "BorderBrush", "CardBorderBrush",
        "HairlineBrush", "LineStrongBrush", "DangerBrush", "DangerBackgroundBrush", "RecordRedBrush",
        "WarningBrush", "WarningBackgroundBrush", "ScrimBrush", "DisabledTextBrush",
        "PrimaryDisabledTextBrush", "FocusBrush", "FieldBorderBrush"
    ];

    // Atlas Dark (exact macOS AtlasStyle.swift dark tokens, WCAG >= 4.5:1 text / >= 3:1 interactive edges)
    private static readonly IReadOnlyDictionary<string, Color> Dark = Palette(
        ("BackgroundBrush", "#2F3136"),
        ("TopBarBrush", "#34363C"),
        ("PanelBrush", "#3A3D44"),
        ("FieldBrush", "#43464E"),
        ("PanelRaisedBrush", "#43464E"),
        ("PanelHoverBrush", "#383B42"),
        ("SelectedBrush", "#40434B"),
        ("MintBrush", "#60A5FA"),
        ("MintDarkBrush", "#43464E"),
        ("AccentTextBrush", "#A5CDFD"),
        ("PaperBrush", "#F6F4F0"),
        ("InkBrush", "#1D1A17"),
        ("TextBrush", "#EEF0F3"),
        ("MutedTextBrush", "#C9CDD4"),
        ("FaintTextBrush", "#9DA2AB"),
        ("BorderBrush", "#545863"),
        ("CardBorderBrush", "#484C56"),
        ("HairlineBrush", "#43464E"),
        ("LineStrongBrush", "#575B66"),
        ("DangerBrush", "#FF9B92"),
        ("DangerBackgroundBrush", "#4D3537"),
        ("RecordRedBrush", "#EF4444"),
        ("WarningBrush", "#F2C879"),
        ("WarningBackgroundBrush", "#38342A"),
        ("ScrimBrush", "#D8222428"),
        ("DisabledTextBrush", "#C9CDD4"),
        ("PrimaryDisabledTextBrush", "#1D1A17"),
        ("FocusBrush", "#EEF0F3"),
        ("FieldBorderBrush", "#9EA3AD"));

    // Atlas Light (exact macOS AtlasStyle.swift warm stone paper light tokens)
    private static readonly IReadOnlyDictionary<string, Color> Light = Palette(
        ("BackgroundBrush", "#F6F4F0"),
        ("TopBarBrush", "#F1EEE9"),
        ("PanelBrush", "#FFFFFF"),
        ("FieldBrush", "#EAE7E1"),
        ("PanelRaisedBrush", "#EAE7E1"),
        ("PanelHoverBrush", "#EFEBE5"),
        ("SelectedBrush", "#E6E2DA"),
        ("MintBrush", "#1D4ED8"),
        ("MintDarkBrush", "#E6E2DA"),
        ("AccentTextBrush", "#1D4ED8"),
        ("PaperBrush", "#1D1A17"),
        ("InkBrush", "#F6F4F0"),
        ("TextBrush", "#1D1A17"),
        ("MutedTextBrush", "#55524C"),
        ("FaintTextBrush", "#67635C"),
        ("BorderBrush", "#CFCBC2"),
        ("CardBorderBrush", "#DFDCD5"),
        ("HairlineBrush", "#E3DFD8"),
        ("LineStrongBrush", "#C9C5BC"),
        ("DangerBrush", "#A8231B"),
        ("DangerBackgroundBrush", "#FBE9E7"),
        ("RecordRedBrush", "#DC2626"),
        ("WarningBrush", "#7A4A00"),
        ("WarningBackgroundBrush", "#FFF4E0"),
        ("ScrimBrush", "#D8F1EEE9"),
        ("DisabledTextBrush", "#55524C"),
        ("PrimaryDisabledTextBrush", "#F6F4F0"),
        ("FocusBrush", "#1D1A17"),
        ("FieldBorderBrush", "#78746C"));

    public static AppTheme Current { get; private set; } = AppTheme.GrafitoDark;

    public static AppTheme Detect()
    {
        if (SystemParameters.HighContrast)
            return AppTheme.HighContrast;
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            if (key?.GetValue("AppsUseLightTheme") is int useLight)
                return useLight == 0 ? AppTheme.GrafitoDark : AppTheme.GrafitoLight;
        }
        catch
        {
            // Keep Atlas Dark default on restricted systems.
        }
        return AppTheme.GrafitoDark;
    }

    public static IReadOnlyDictionary<string, Color> ColorsFor(AppTheme theme) => theme switch
    {
        AppTheme.GrafitoLight => Light,
        AppTheme.HighContrast => HighContrastColors(),
        _ => Dark
    };

    public static void Initialize(Application app)
    {
        Apply(app, Detect());
        EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent,
            new RoutedEventHandler((sender, _) => { if (sender is Window window) ApplyTitleBar(window); }));
        SystemParameters.StaticPropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(SystemParameters.HighContrast))
                app.Dispatcher.BeginInvoke(() => Apply(app, Detect()));
        };
        SystemEvents.UserPreferenceChanged += (_, e) =>
        {
            if (e.Category is UserPreferenceCategory.General or UserPreferenceCategory.Color or UserPreferenceCategory.VisualStyle)
                app.Dispatcher.BeginInvoke(() => Apply(app, Detect()));
        };
    }

    public static void Apply(Application app, AppTheme theme)
    {
        Current = theme;
        foreach (var (key, color) in ColorsFor(theme))
        {
            var brush = new SolidColorBrush(color);
            brush.Freeze();
            app.Resources[key] = brush;
        }
        app.Resources["DisabledOpacity"] = theme == AppTheme.HighContrast ? 1.0 : 0.45;
        app.Resources["CardBorderThickness"] = new Thickness(1);
        foreach (Window window in app.Windows)
            ApplyTitleBar(window);
    }

    private static IReadOnlyDictionary<string, Color> HighContrastColors()
    {
        var window = SystemColors.WindowColor;
        var text = SystemColors.WindowTextColor;
        var highlight = SystemColors.HighlightColor;
        var warning = HighContrastWarning(window, text, highlight);
        return new Dictionary<string, Color>
        {
            ["BackgroundBrush"] = window,
            ["TopBarBrush"] = window,
            ["PanelBrush"] = window,
            ["FieldBrush"] = window,
            ["PanelRaisedBrush"] = window,
            ["PanelHoverBrush"] = window,
            ["SelectedBrush"] = window,
            ["MintBrush"] = highlight,
            ["MintDarkBrush"] = window,
            ["AccentTextBrush"] = highlight,
            ["PaperBrush"] = SystemColors.ControlColor,
            ["InkBrush"] = SystemColors.ControlTextColor,
            ["TextBrush"] = text,
            ["MutedTextBrush"] = text,
            ["FaintTextBrush"] = text,
            ["BorderBrush"] = text,
            ["CardBorderBrush"] = text,
            ["HairlineBrush"] = text,
            ["LineStrongBrush"] = text,
            ["DangerBrush"] = text,
            ["DangerBackgroundBrush"] = window,
            ["RecordRedBrush"] = highlight,
            ["WarningBrush"] = warning,
            ["WarningBackgroundBrush"] = window,
            ["ScrimBrush"] = window,
            ["DisabledTextBrush"] = SystemColors.GrayTextColor,
            ["PrimaryDisabledTextBrush"] = SystemColors.GrayTextColor,
            ["FocusBrush"] = highlight,
            ["FieldBorderBrush"] = text
        };
    }

    private static Color HighContrastWarning(Color window, Color text, Color highlight)
    {
        var hotTrack = SystemColors.HotTrackColor;
        if (hotTrack != text && Contrast(hotTrack, window) >= 4.5)
            return hotTrack;
        return highlight != text && Contrast(highlight, window) >= 4.5 ? highlight : text;
    }

    private static IReadOnlyDictionary<string, Color> Palette(params (string Key, string Hex)[] entries) =>
        entries.ToDictionary(e => e.Key, e => (Color)ColorConverter.ConvertFromString(e.Hex));

    private static void ApplyTitleBar(Window window)
    {
        try
        {
            var handle = new WindowInteropHelper(window).Handle;
            if (handle == IntPtr.Zero)
                return;
            var dark = Current == AppTheme.GrafitoDark ? 1 : 0;
            _ = DwmSetWindowAttribute(handle, DwmUseImmersiveDarkMode, ref dark, sizeof(int));
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
        }
    }

    private const int DwmUseImmersiveDarkMode = 20;

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    /// <summary>WCAG relative-luminance contrast ratio.</summary>
    public static double Contrast(Color first, Color second)
    {
        static double Linear(byte channel)
        {
            var value = channel / 255d;
            return value <= 0.04045 ? value / 12.92 : Math.Pow((value + 0.055) / 1.055, 2.4);
        }
        static double Luminance(Color c) => 0.2126 * Linear(c.R) + 0.7152 * Linear(c.G) + 0.0722 * Linear(c.B);
        var a = Luminance(first);
        var b = Luminance(second);
        return (Math.Max(a, b) + 0.05) / (Math.Min(a, b) + 0.05);
    }
}
