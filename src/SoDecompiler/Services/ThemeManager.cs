using System.Windows;

namespace SoDecompiler.Services;

public enum AppTheme
{
    Dark,
    Light
}

public static class ThemeManager
{
    private static ResourceDictionary? _currentTheme;

    public static AppTheme Current { get; private set; } = AppTheme.Dark;

    public static AppTheme Parse(string? value) =>
        string.Equals(value, nameof(AppTheme.Light), StringComparison.OrdinalIgnoreCase)
            ? AppTheme.Light
            : AppTheme.Dark;

    public static string ToSettingValue(AppTheme theme) =>
        theme == AppTheme.Light ? nameof(AppTheme.Light) : nameof(AppTheme.Dark);

    public static void Apply(AppTheme theme)
    {
        Current = theme;
        if (Application.Current is not { } application)
        {
            return;
        }

        string assemblyName = typeof(ThemeManager).Assembly.GetName().Name ?? "SoDecompiler";
        var dictionary = new ResourceDictionary
        {
            Source = new Uri(
                $"pack://application:,,,/{assemblyName};component/Themes/{theme}.xaml",
                UriKind.Absolute)
        };

        var merged = application.Resources.MergedDictionaries;
        if (_currentTheme is not null)
        {
            merged.Remove(_currentTheme);
        }

        var previous = merged.FirstOrDefault(dictionaryEntry =>
            dictionaryEntry.Source?.OriginalString.Contains(
                "Themes/", StringComparison.OrdinalIgnoreCase) == true);
        if (previous is not null)
        {
            merged.Remove(previous);
        }

        merged.Insert(0, dictionary);
        _currentTheme = dictionary;
    }
}
