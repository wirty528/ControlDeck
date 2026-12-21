using System.Globalization;
using ControlDeck.Core.Models;

namespace ControlDeck.Core.Localization;

/// <summary>
/// Lightweight, zero-dependency RU/EN localization registry shared across Core and WinUI 3 layers.
/// </summary>
public static class Loc
{
    private static string _currentCode = ResolveLanguageCode(AppLanguagePreference.System);

    public static string CurrentLanguageCode => _currentCode;
    public static bool IsRussian => string.Equals(_currentCode, "ru", StringComparison.OrdinalIgnoreCase);

    public static event EventHandler<string>? LanguageChanged;

    public static string ResolveLanguageCode(AppLanguagePreference preference, CultureInfo? systemCulture = null)
    {
        return preference switch
        {
            AppLanguagePreference.Russian => "ru",
            AppLanguagePreference.English => "en",
            _ => string.Equals((systemCulture ?? CultureInfo.CurrentUICulture).TwoLetterISOLanguageName, "ru", StringComparison.OrdinalIgnoreCase)
                ? "ru"
                : "en"
        };
    }

    public static void ApplyPreference(AppLanguagePreference preference, CultureInfo? systemCulture = null)
    {
        var next = ResolveLanguageCode(preference, systemCulture);
        if (string.Equals(_currentCode, next, StringComparison.OrdinalIgnoreCase))
            return;

        _currentCode = next;
        LanguageChanged?.Invoke(null, _currentCode);
    }

    public static string GetSystemLanguageDisplay(CultureInfo? systemCulture = null)
    {
        var culture = systemCulture ?? CultureInfo.CurrentUICulture;
        string native = culture.NativeName;
        if (!string.IsNullOrEmpty(native))
        {
            native = char.ToUpper(native[0], culture) + native[1..];
        }
        else
        {
            native = culture.EnglishName;
        }

        return $"{native} ({culture.Name})";
    }

    /// <summary>
    /// Returns the localized string matching the active language.
    /// </summary>
    public static string Pick(string ru, string en) => IsRussian ? ru : en;
}
