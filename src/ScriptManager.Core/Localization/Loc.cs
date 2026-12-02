using System.ComponentModel;
using System.Globalization;

namespace ScriptManager.Core.Localization;

/// <summary>
/// Central runtime localization service supporting English, Simplified Chinese, and Traditional Chinese.
/// Raises <see cref="PropertyChanged"/> and <see cref="LanguageChanged"/> on language switches so Avalonia
/// bindings and ViewModels update immediately without restarting.
/// </summary>
public sealed class Loc : INotifyPropertyChanged
{
    public static Loc Instance { get; } = new();

    private AppLanguage _currentLanguage = AppLanguage.ZhHans;
    private string _currentPreference = AppLanguageHelper.SystemPreference;

    private Loc()
    {
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public static event Action<AppLanguage>? LanguageChanged;

    public static AppLanguage CurrentLanguage => Instance._currentLanguage;

    public static string CurrentPreference => Instance._currentPreference;

    public static string AppName => Get("App_Name");

    public string this[string key] => Get(key);

    public static void SetLanguage(string? preference, CultureInfo? systemCulture = null)
    {
        var normalized = AppLanguageHelper.NormalizePreference(preference);
        var resolved = AppLanguageHelper.ResolvePreference(normalized, systemCulture);

        var changed = Instance._currentLanguage != resolved ||
                      !string.Equals(Instance._currentPreference, normalized, StringComparison.OrdinalIgnoreCase);

        Instance._currentPreference = normalized;
        Instance._currentLanguage = resolved;

        if (changed)
        {
            Instance.NotifyAllChanged();
            LanguageChanged?.Invoke(resolved);
        }
    }

    public static void SetLanguage(AppLanguage language)
    {
        SetLanguage(language.ToCode());
    }

    public static string Get(string key) => Get(key, Instance._currentLanguage);

    public static string Get(string key, AppLanguage language)
    {
        if (string.IsNullOrEmpty(key))
            return string.Empty;

        var table = Translations.GetTable(language);
        if (table.TryGetValue(key, out var value))
            return value;

        if (language != AppLanguage.ZhHans && Translations.ZhHans.TryGetValue(key, out var zhFallback))
            return zhFallback;

        if (language != AppLanguage.En && Translations.En.TryGetValue(key, out var enFallback))
            return enFallback;

        return key;
    }

    public static string Format(string key, params object?[] args)
    {
        var template = Get(key);
        return args.Length == 0 ? template : string.Format(CultureInfo.CurrentCulture, template, args);
    }

    public static IReadOnlyCollection<string> GetKeys(AppLanguage language)
        => Translations.GetTable(language).Keys.ToArray();

    private void NotifyAllChanged()
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("Item"));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("Item[]"));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));
    }
}
