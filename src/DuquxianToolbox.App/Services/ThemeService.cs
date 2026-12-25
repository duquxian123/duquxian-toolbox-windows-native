using System.Windows;
using Microsoft.Win32;

namespace DuquxianToolbox.App.Services;

public enum AppTheme
{
    System,
    Light,
    Dark,
}

/// <summary>
/// 负责在浅色 / 深色配色字典之间切换。配色字典始终放在 Application.Resources.MergedDictionaries 的第 0 位，
/// Controls.xaml 与各视图一律通过 DynamicResource 引用颜色，切换时界面自动刷新。
/// </summary>
public sealed class ThemeService
{
    private const string LightPalette = "Themes/Palette.Light.xaml";
    private const string DarkPalette = "Themes/Palette.Dark.xaml";

    private string? _appliedSource;

    public AppTheme Current { get; private set; } = AppTheme.System;

    public bool IsDark { get; private set; }

    public event EventHandler? ThemeChanged;

    public static AppTheme Parse(string? value) => value switch
    {
        "Light" => AppTheme.Light,
        "Dark" => AppTheme.Dark,
        _ => AppTheme.System,
    };

    public static string ToSettingValue(AppTheme theme) => theme.ToString();

    public void Apply(AppTheme theme)
    {
        Current = theme;
        var dark = theme switch
        {
            AppTheme.Dark => true,
            AppTheme.Light => false,
            _ => IsSystemDark(),
        };

        var source = dark ? DarkPalette : LightPalette;
        var changed = IsDark != dark || _appliedSource != source;
        IsDark = dark;

        var app = Application.Current;
        if (app is null)
        {
            return;
        }

        var dictionaries = app.Resources.MergedDictionaries;
        var palette = new ResourceDictionary
        {
            Source = new Uri(source, UriKind.Relative),
        };

        if (dictionaries.Count > 0 && IsPalette(dictionaries[0]))
        {
            dictionaries[0] = palette;
        }
        else
        {
            dictionaries.Insert(0, palette);
        }

        _appliedSource = source;
        if (changed)
        {
            ThemeChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>系统主题变化时，仅在“跟随系统”模式下重新应用。</summary>
    public void RefreshFromSystem()
    {
        if (Current == AppTheme.System)
        {
            Apply(AppTheme.System);
        }
    }

    private static bool IsPalette(ResourceDictionary dictionary)
    {
        var text = dictionary.Source?.OriginalString;
        return text is not null && text.Contains("Palette.", StringComparison.Ordinal);
    }

    private static bool IsSystemDark()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue("AppsUseLightTheme") is int value && value == 0;
        }
        catch
        {
            return false;
        }
    }
}
