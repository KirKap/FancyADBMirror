using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;

namespace FancyADBMirror.App;

public enum AppTheme
{
    Light,
    Dark,
    HighContrast,
}

public enum ThemePreference
{
    System,
    Light,
    Dark,
}

/// <summary>Тёмная/светлая/высококонтрастная тема: кисти по ролям из DESIGN.md, реакция на смену темы Windows.</summary>
public static class ThemeManager
{
    public static AppTheme Current { get; private set; } = AppTheme.Light;
    public static ThemePreference Preference { get; private set; } = ThemePreference.System;
    public static bool AnimationsEnabled => SystemParameters.ClientAreaAnimation;
    public static event Action? ThemeChanged;

    private static ResourceDictionary? _themeDictionary;
    private static bool _initialized;

    public static ThemePreference ParsePreference(string? value) => value?.Trim().ToLowerInvariant() switch
    {
        "light" => ThemePreference.Light,
        "dark" => ThemePreference.Dark,
        _ => ThemePreference.System,
    };

    public static string PreferenceName(ThemePreference preference) => preference switch
    {
        ThemePreference.Light => "light",
        ThemePreference.Dark => "dark",
        _ => "system",
    };

    public static void SetPreference(ThemePreference preference)
    {
        Preference = preference;
        Apply();
    }

    public static void Init(ThemePreference preference = ThemePreference.System)
    {
        if (_initialized) return;
        Preference = preference;
        _initialized = true;
        Apply();
        try
        {
            SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
            SystemParameters.StaticPropertyChanged += OnStaticPropertyChanged;
        }
        catch { }
    }

    public static void Shutdown()
    {
        if (!_initialized) return;
        _initialized = false;
        try
        {
            SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
            SystemParameters.StaticPropertyChanged -= OnStaticPropertyChanged;
        }
        catch { }
    }

    private static void OnUserPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        if (e.Category is UserPreferenceCategory.General or UserPreferenceCategory.Color or UserPreferenceCategory.Accessibility or UserPreferenceCategory.VisualStyle)
            Dispatch(Apply);
    }

    private static void OnStaticPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(SystemParameters.HighContrast) or nameof(SystemParameters.ClientAreaAnimation))
            Dispatch(Apply);
    }

    private static void Dispatch(Action action)
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null) return;
        if (dispatcher.CheckAccess()) action();
        else dispatcher.BeginInvoke(action);
    }

    public static void Apply()
    {
        var app = Application.Current;
        if (app is null) return;
        // Высокая контрастность приоритетна; ручной выбор действует только вне неё, «Системная» следует теме Windows.
        var theme = SystemParameters.HighContrast
            ? AppTheme.HighContrast
            : Preference switch
            {
                ThemePreference.Light => AppTheme.Light,
                ThemePreference.Dark => AppTheme.Dark,
                _ => IsLightSystemTheme() ? AppTheme.Light : AppTheme.Dark,
            };
        var merged = app.Resources.MergedDictionaries;
        if (theme == Current && _themeDictionary is not null && merged.Count > 0 && ReferenceEquals(merged[0], _themeDictionary)) return;
        Current = theme;
        _themeDictionary = Build(theme);
        if (_themeDictionary is not null && merged.Count > 0 && merged[0].Contains("__fancyadbmirrorTheme"))
            merged[0] = _themeDictionary;
        else
            merged.Insert(0, _themeDictionary);
        ThemeChanged?.Invoke();
        foreach (var window in app.Windows.OfType<Window>())
            WindowHelper.ApplyTitleBar(window, theme == AppTheme.Dark);
    }

    public static Brush GetBrush(string key) =>
        Application.Current?.TryFindResource(key) as Brush ?? Brushes.Black;

    private static bool IsLightSystemTheme()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            if (key?.GetValue("AppsUseLightTheme") is int value) return value != 0;
        }
        catch { }
        return true;
    }

    private static ResourceDictionary Build(AppTheme theme)
    {
        var d = new ResourceDictionary { ["__fancyadbmirrorTheme"] = theme.ToString() };
        void Set(string key, string light, string dark) => d[key] = MakeBrush(theme == AppTheme.Dark ? dark : light);
        void SetColor(string key, string light, string dark) => d[key] = MakeColor(theme == AppTheme.Dark ? dark : light);

        if (theme == AppTheme.HighContrast)
        {
            d["WindowBg"] = SystemColors.WindowBrush;
            d["SurfaceBg"] = SystemColors.WindowBrush;
            d["SeparatorBrush"] = SystemColors.ControlDarkBrush;
            d["InputBorder"] = SystemColors.ControlDarkDarkBrush;
            d["TextPrimary"] = SystemColors.WindowTextBrush;
            d["TextSecondary"] = SystemColors.WindowTextBrush;
            d["Accent"] = SystemColors.HighlightBrush;
            d["OnAccent"] = SystemColors.HighlightTextBrush;
            d["AccentHover"] = SystemColors.HighlightBrush;
            d["AccentPressed"] = SystemColors.HighlightBrush;
            d["RowHover"] = SystemColors.ControlBrush;
            d["RowPressed"] = SystemColors.ControlBrush;
            d["SelectionBg"] = SystemColors.ControlBrush;
            d["Success"] = SystemColors.WindowTextBrush;
            d["Warning"] = SystemColors.WindowTextBrush;
            d["Error"] = SystemColors.WindowTextBrush;
            d["DisabledBg"] = SystemColors.ControlBrush;
            d["FocusBrush"] = SystemColors.HighlightBrush;
            d["ShadowColor"] = Colors.Black;
            return d;
        }

        Set("WindowBg", "#F3F6F6", "#191E20");
        Set("SurfaceBg", "#FFFFFF", "#232A2D");
        Set("SeparatorBrush", "#D6DFDF", "#404B4E");
        Set("InputBorder", "#778687", "#869698");
        Set("TextPrimary", "#172628", "#F1F6F5");
        Set("TextSecondary", "#506265", "#B7C6C7");
        Set("Accent", "#006B64", "#71DED0");
        Set("OnAccent", "#FFFFFF", "#102A28");
        Set("AccentHover", "#005D57", "#88E9DD");
        Set("AccentPressed", "#004F49", "#58CABB");
        Set("RowHover", "#EDF3F3", "#2D373A");
        Set("RowPressed", "#E1EBEA", "#364447");
        Set("SelectionBg", "#D9EFEB", "#183F3C");
        Set("Success", "#216B40", "#8ED6A6");
        Set("Warning", "#855100", "#F4C477");
        Set("Error", "#AD292E", "#FFAAA6");
        Set("DisabledBg", "#E1EBEA", "#364447");
        Set("FocusBrush", "#006B64", "#71DED0");
        SetColor("ShadowColor", "#172628", "#000000");
        return d;
    }

    private static SolidColorBrush MakeBrush(string hex) => Freeze(new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex)));

    private static Color MakeColor(string hex) => (Color)ColorConverter.ConvertFromString(hex);

    private static SolidColorBrush Freeze(SolidColorBrush brush)
    {
        brush.Freeze();
        return brush;
    }
}
