namespace ScriptManager.Core.Localization;

internal static partial class Translations
{
    public static IReadOnlyDictionary<string, string> GetTable(AppLanguage language) => language switch
    {
        AppLanguage.ZhHans => ZhHans,
        AppLanguage.ZhHant => ZhHant,
        _ => En
    };
}
