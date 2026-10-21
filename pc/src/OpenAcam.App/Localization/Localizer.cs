using System.ComponentModel;
using System.Globalization;
using System.Resources;

namespace OpenAcam.App.Localization;

public enum AppLanguage
{
    System,
    English,
    Spanish,
}

/// <summary>
/// UI strings from Strings.resx (English) and Strings.es.resx (Spanish), switchable at runtime.
/// XAML binds through <see cref="TrExtension"/>; code uses the indexer or <see cref="Format"/>.
/// </summary>
public sealed class Localizer : INotifyPropertyChanged
{
    private static readonly ResourceManager Resources = new("OpenAcam.App.Localization.Strings", typeof(Localizer).Assembly);
    private static readonly CultureInfo SystemCulture = CultureInfo.InstalledUICulture;

    private Localizer()
    {
    }

    public static Localizer Instance { get; } = new();

    public CultureInfo Culture { get; private set; } = CultureInfo.CurrentUICulture;

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>Raised after the language changed, for text built in code.</summary>
    public event Action? LanguageChanged;

    public string this[string key] => Resources.GetString(key, Culture) ?? $"!{key}!";

    public string Format(string key, params object?[] args) => string.Format(Culture, this[key], args);

    public bool Contains(string key) => Resources.GetString(key, Culture) is not null;

    public void Apply(AppLanguage language)
    {
        Culture = language switch
        {
            AppLanguage.English => CultureInfo.GetCultureInfo("en"),
            AppLanguage.Spanish => CultureInfo.GetCultureInfo("es"),
            _ => SystemCulture,
        };
        CultureInfo.CurrentUICulture = Culture;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Culture)));
        LanguageChanged?.Invoke();
    }

    public static AppLanguage ParseLanguage(string? value) => value switch
    {
        "en" => AppLanguage.English,
        "es" => AppLanguage.Spanish,
        _ => AppLanguage.System,
    };

    public static string ToSettingValue(AppLanguage language) => language switch
    {
        AppLanguage.English => "en",
        AppLanguage.Spanish => "es",
        _ => "system",
    };
}
