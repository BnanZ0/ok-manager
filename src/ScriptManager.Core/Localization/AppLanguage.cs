using System.Globalization;

namespace ScriptManager.Core.Localization;

public enum AppLanguage
{
    En,
    ZhHans,
    ZhHant
}

public static class AppLanguageHelper
{
    public const string SystemPreference = "System";
    public const string EnCode = "en";
    public const string ZhHansCode = "zh-Hans";
    public const string ZhHantCode = "zh-Hant";

    public static string ToCode(this AppLanguage language) => language switch
    {
        AppLanguage.ZhHans => ZhHansCode,
        AppLanguage.ZhHant => ZhHantCode,
        _ => EnCode
    };

    public static string NormalizePreference(string? preference)
    {
        if (string.IsNullOrWhiteSpace(preference) ||
            string.Equals(preference, SystemPreference, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(preference, "auto", StringComparison.OrdinalIgnoreCase))
        {
            return SystemPreference;
        }

        if (TryParseLanguageCode(preference, out var lang))
            return lang.ToCode();

        return SystemPreference;
    }

    public static AppLanguage ResolvePreference(string? preference, CultureInfo? systemCulture = null)
    {
        var normalized = NormalizePreference(preference);
        if (normalized == SystemPreference)
            return FromCulture(systemCulture ?? CultureInfo.CurrentUICulture);

        return TryParseLanguageCode(normalized, out var lang) ? lang : AppLanguage.En;
    }

    public static bool TryParseLanguageCode(string? code, out AppLanguage language)
    {
        language = AppLanguage.En;
        if (string.IsNullOrWhiteSpace(code))
            return false;

        var trimmed = code.Trim();
        if (trimmed.Equals("en", StringComparison.OrdinalIgnoreCase) ||
            trimmed.StartsWith("en-", StringComparison.OrdinalIgnoreCase))
        {
            language = AppLanguage.En;
            return true;
        }

        if (IsTraditionalChinese(trimmed))
        {
            language = AppLanguage.ZhHant;
            return true;
        }

        if (trimmed.Equals("zh", StringComparison.OrdinalIgnoreCase) ||
            trimmed.StartsWith("zh-", StringComparison.OrdinalIgnoreCase))
        {
            language = AppLanguage.ZhHans;
            return true;
        }

        return false;
    }

    public static AppLanguage FromCulture(CultureInfo? culture)
    {
        if (culture is null)
            return AppLanguage.En;

        var name = culture.Name;
        if (string.IsNullOrWhiteSpace(name))
            return AppLanguage.En;

        if (IsTraditionalChinese(name))
            return AppLanguage.ZhHant;

        if (name.Equals("zh", StringComparison.OrdinalIgnoreCase) ||
            name.StartsWith("zh-", StringComparison.OrdinalIgnoreCase))
        {
            return AppLanguage.ZhHans;
        }

        return AppLanguage.En;
    }

    private static bool IsTraditionalChinese(string tag)
    {
        return tag.Contains("Hant", StringComparison.OrdinalIgnoreCase) ||
               tag.Equals("zh-TW", StringComparison.OrdinalIgnoreCase) ||
               tag.Equals("zh-HK", StringComparison.OrdinalIgnoreCase) ||
               tag.Equals("zh-MO", StringComparison.OrdinalIgnoreCase) ||
               tag.Equals("zh-CHT", StringComparison.OrdinalIgnoreCase);
    }
}
