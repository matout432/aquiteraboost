using System.Globalization;
using System.Reflection;
using System.Text.Json;

namespace Aquitera.GameBooster.Core.Localization;

/// <summary>
/// Translation of user-facing text. The English text is the key (gettext style): a missing translation shows the English
/// text instead of an empty field. Translations live in embedded <c>Localization/&lt;lang&gt;.json</c> files; a test checks
/// that every text wrapped in <see cref="T"/> / <see cref="F"/> and every <c>{l:Tr}</c> in XAML has a French entry.
/// Logs stay in English: only text shown to the user goes through here.
/// </summary>
public static class L
{
    public const string English = "en";
    public const string French = "fr";
    public static readonly IReadOnlyList<string> Supported = [English, French];

    private static readonly Lazy<IReadOnlyDictionary<string, string>> FrenchTable = new(() => Load(French));
    private static volatile string _language = English;

    /// <summary>Language used by <see cref="T"/> and <see cref="F"/>. Set once at startup, before any page is built.</summary>
    public static string Language => _language;

    public static void SetLanguage(string language) =>
        _language = Supported.Contains(language) ? language : English;

    /// <summary>"system" → French if Windows' display language is French, otherwise English.</summary>
    public static string Resolve(string? setting) => setting switch
    {
        English or French => setting,
        _ => CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == French ? French : English,
    };

    public static string T(string english) => Translate(_language, english);

    /// <summary>Translated composite format ("Version {0} is available"), formatted with the current culture.</summary>
    public static string F(string englishFormat, params object?[] args) =>
        string.Format(CultureInfo.CurrentCulture, Translate(_language, englishFormat), args);

    public static string Translate(string language, string english) =>
        language == French && FrenchTable.Value.TryGetValue(english, out var fr) && fr.Length > 0 ? fr : english;

    /// <summary>The embedded table, for tests.</summary>
    public static IReadOnlyDictionary<string, string> Table(string language) =>
        language == French ? FrenchTable.Value : new Dictionary<string, string>();

    private static IReadOnlyDictionary<string, string> Load(string language)
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream($"Aquitera.Localization.{language}.json");
        if (stream is null) return new Dictionary<string, string>();
        return JsonSerializer.Deserialize<Dictionary<string, string>>(stream, new JsonSerializerOptions { AllowTrailingCommas = true, ReadCommentHandling = JsonCommentHandling.Skip })
               ?? new Dictionary<string, string>();
    }
}
