using System.Text.Json;
using Avalonia;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Styling;

namespace PcmSuite.Base.UI.Services;

/// <summary>The look the person chose, kept in this app's own small file: the theme (System, Dark or Light) and the style (Ignition or Classic).</summary>
public static class ThemeSettings
{
    public const string FollowSystem = "System";
    public const string Dark = "Dark";
    public const string Light = "Light";

    /// <summary>The original look: ignition orange and cyan on deep blue-grey, with a header band and cards.</summary>
    public const string Ignition = "Ignition";

    /// <summary>The plain look of the PCM Hammer and PCM Logger apps: Fluent greys and a lavender accent.</summary>
    public const string Classic = "Classic";

    /// <summary>Every style, in the order the Settings page lists them. A new style is a file in Styles/Themes plus an entry here.</summary>
    public static readonly string[] Styles = { Ignition, Classic };

    // Each style's variants start from the plain Dark or Light, so a style only has to name the brushes it changes.
    public static readonly ThemeVariant ClassicDark = new("ClassicDark", ThemeVariant.Dark);
    public static readonly ThemeVariant ClassicLight = new("ClassicLight", ThemeVariant.Light);

    // The Fluent accent colours (selection, tabs, focus rings) are not per-variant, so a style that changes the accent sets these.
    private static readonly string[] AccentKeys =
    {
        "SystemAccentColor", "SystemAccentColorLight1", "SystemAccentColorLight2", "SystemAccentColorLight3",
        "SystemAccentColorDark1", "SystemAccentColorDark2", "SystemAccentColorDark3",
    };
    private static readonly string[] ClassicAccent = { "#9B8AFF", "#B3A6FF", "#C9BFFF", "#DDD6FF", "#7E6BF0", "#6A57D8", "#5645BC" };

    /// <summary>The style used until the person picks one. A host may change this at startup (the standalone PcmLogger opens in Classic).</summary>
    public static string DefaultStyle { get; set; } = Ignition;

    private static string FilePath => System.IO.Path.Combine(AppFolders.DataFolder, "settings.json");

    private sealed class Stored
    {
        public string Theme { get; set; } = Dark;
        public string? Style { get; set; }
    }

    private static Stored Read()
    {
        try
        {
            if (File.Exists(FilePath)) return JsonSerializer.Deserialize<Stored>(File.ReadAllText(FilePath)) ?? new Stored();
        }
        catch { /* unreadable settings: use the defaults */ }
        return new Stored();
    }

    private static void Write(Stored s)
    {
        try
        {
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(s));
        }
        catch { /* not being able to remember the choice is not worth interrupting the user */ }
    }

    public static string Load()
    {
        // GMPCMTUNER_THEME=System|Dark|Light overrides the saved choice (for checking a look without changing the setting).
        var forced = Environment.GetEnvironmentVariable("GMPCMTUNER_THEME");
        if (forced is FollowSystem or Dark or Light) return forced;
        var theme = Read().Theme;
        return theme is FollowSystem or Dark or Light ? theme : Dark;
    }

    public static string LoadStyle()
    {
        // GMPCMTUNER_STYLE=Ignition|Classic overrides the saved choice, the same way.
        var forced = Environment.GetEnvironmentVariable("GMPCMTUNER_STYLE");
        if (forced is not null && Array.IndexOf(Styles, forced) >= 0) return forced;
        var style = Read().Style;
        return style is not null && Array.IndexOf(Styles, style) >= 0 ? style : DefaultStyle;
    }

    public static void Save(string theme)
    {
        var s = Read();
        s.Theme = theme;
        Write(s);
    }

    public static void SaveStyle(string style)
    {
        var s = Read();
        s.Style = style;
        Write(s);
    }

    /// <summary>True for Dark and for every style's dark variant. Controls that draw their own colours use this, not a comparison with <see cref="ThemeVariant.Dark"/>.</summary>
    public static bool IsDark(ThemeVariant? variant) => variant is not null && (variant == ThemeVariant.Dark || variant.InheritVariant == ThemeVariant.Dark);
    // (A control that is not on screen yet has no variant, so null is allowed and means "not dark", as the old comparison did.)

    /// <summary>Applies the theme in the saved style.</summary>
    public static void Apply(string theme) => Apply(theme, LoadStyle());

    public static void Apply(string theme, string style)
    {
        var app = Application.Current;
        if (app is null) return;
        DialogEscape.Install();
        bool classic = style == Classic;

        // Ignition is the plain Dark/Light variants. Classic uses its own variants, which cannot be "follow the system",
        // so System is turned into Dark or Light here and followed while the program runs.
        bool dark = theme switch
        {
            Dark => true,
            Light => false,
            _ => app.PlatformSettings?.GetColorValues().ThemeVariant != PlatformThemeVariant.Light,
        };
        if (classic)
            app.RequestedThemeVariant = dark ? ClassicDark : ClassicLight;
        else
            app.RequestedThemeVariant = theme switch { Light => ThemeVariant.Light, Dark => ThemeVariant.Dark, _ => ThemeVariant.Default };

        for (int i = 0; i < AccentKeys.Length; i++)
        {
            if (classic) app.Resources[AccentKeys[i]] = Color.Parse(ClassicAccent[i]);
            else app.Resources.Remove(AccentKeys[i]);
        }

        FollowSystemChanges(theme == FollowSystem && classic);
    }

    private static bool _following;

    private static void FollowSystemChanges(bool want)
    {
        var settings = Application.Current?.PlatformSettings;
        if (settings is null || want == _following) return;
        _following = want;
        if (want) settings.ColorValuesChanged += OnSystemChanged;
        else settings.ColorValuesChanged -= OnSystemChanged;
    }

    private static void OnSystemChanged(object? sender, PlatformColorValues e)
    {
        if (_following) Avalonia.Threading.Dispatcher.UIThread.Post(() => Apply(FollowSystem, Classic));
    }
}
