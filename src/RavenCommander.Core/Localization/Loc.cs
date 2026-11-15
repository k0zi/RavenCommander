using System.Collections.Frozen;
using System.Globalization;
using System.Text.Json;

namespace RavenCommander.Core.Localization;

/// <summary>
/// U04: the texts of the program in the chosen language. The key of a text is its English source
/// (gettext style), so English needs no catalog and a missing translation shows the English text.
/// Catalogs: the embedded lang/&lt;code&gt;.json, overridden key by key by &lt;config&gt;/lang/&lt;code&gt;.json.
/// The language is chosen once at startup; a change takes effect after a restart.
/// </summary>
public static class Loc
{
    /// <summary>The supported languages: code and native name.</summary>
    public static IReadOnlyList<(string Code, string Name)> SupportedLanguages { get; } =
    [
        ("en", "English"),
        ("hu", "Magyar"),
        ("de", "Deutsch"),
        ("fr", "Français"),
        ("es", "Español"),
        ("pt", "Português"),
        ("zh-Hans", "简体中文"),
        ("ja", "日本語"),
    ];

    private static FrozenDictionary<string, string> _catalog = FrozenDictionary<string, string>.Empty;

    /// <summary>The language in use ("en" until <see cref="Initialize"/>).</summary>
    public static string Language { get; private set; } = "en";

    /// <summary>The text in the chosen language (the English source when there is no translation).</summary>
    public static string T(string text) => _catalog.TryGetValue(text, out var t) ? t : text;

    /// <summary>Translates a composite format string, then formats it with the current culture.</summary>
    public static string F(string format, params object?[] args) =>
        string.Format(CultureInfo.CurrentCulture, T(format), args);

    /// <summary>
    /// A text with a count: <paramref name="forms"/> is "singular|plural" in English (the catalog value holds
    /// the forms of the language, separated by '|'); <paramref name="count"/> chooses the form, then it is
    /// formatted with <paramref name="args"/>.
    /// </summary>
    public static string P(string forms, double count, params object?[] args)
    {
        var translated = T(forms);
        var parts = translated.Split('|');
        // a translation of another language's plural rules (e.g. one form only) falls back to the English forms
        var form = parts[Math.Min(PluralIndex(ReferenceEquals(translated, forms) ? "en" : Language, count), parts.Length - 1)];
        return string.Format(CultureInfo.CurrentCulture, form, args);
    }

    /// <summary>The CLDR cardinal plural form index (0 = one, 1 = other) of the languages shipped.</summary>
    public static int PluralIndex(string language, double count) => language switch
    {
        "hu" or "zh-Hans" or "ja" => 0, // a single form
        "fr" => count is >= 0 and < 2 ? 0 : 1,
        _ => count == 1 ? 0 : 1,
    };

    /// <summary>How many plural forms a catalog value of the language has.</summary>
    public static int PluralFormCount(string language) => language is "hu" or "zh-Hans" or "ja" ? 1 : 2;

    /// <summary>
    /// Chooses the language: <paramref name="code"/> when supported, otherwise (empty or "auto") the system
    /// language. Loads its catalog and, when <paramref name="setCulture"/>, makes it the culture of the process.
    /// </summary>
    public static void Initialize(string? code, string? userDirectory = null, bool setCulture = true)
    {
        var language = Normalize(code) ?? ResolveSystemLanguage();
        var catalog = new Dictionary<string, string>(LoadEmbedded(language), StringComparer.Ordinal);
        if (userDirectory is not null)
            foreach (var (key, value) in LoadFile(Path.Combine(userDirectory, "lang", language + ".json")))
                catalog[key] = value;
        _catalog = catalog.ToFrozenDictionary(StringComparer.Ordinal);
        Language = language;
        if (setCulture)
        {
            var culture = CultureInfo.GetCultureInfo(language);
            CultureInfo.DefaultThreadCurrentCulture = culture;
            CultureInfo.DefaultThreadCurrentUICulture = culture;
            CultureInfo.CurrentCulture = culture;
            CultureInfo.CurrentUICulture = culture;
        }
    }

    /// <summary>The supported language code for a code or locale name (e.g. "hu_HU.UTF-8" → "hu"); null when none.</summary>
    public static string? Normalize(string? code)
    {
        if (string.IsNullOrWhiteSpace(code) || code.Equals("auto", StringComparison.OrdinalIgnoreCase))
            return null;
        var c = code.Trim();
        var cut = c.IndexOfAny(['.', '@']);
        if (cut >= 0)
            c = c[..cut];
        if (c.Equals("zh-Hans", StringComparison.OrdinalIgnoreCase))
            return "zh-Hans";
        var lang = c.Split('_', '-')[0].ToLowerInvariant();
        return lang switch
        {
            "zh" => "zh-Hans",
            _ => SupportedLanguages.Any(l => l.Code == lang) ? lang : null,
        };
    }

    /// <summary>The language of the session: LC_ALL, LC_MESSAGES, then LANG; English when none is supported.</summary>
    public static string ResolveSystemLanguage(Func<string, string?>? environment = null)
    {
        environment ??= Environment.GetEnvironmentVariable;
        foreach (var name in (string[])["LC_ALL", "LC_MESSAGES", "LANG"])
        {
            var value = environment(name);
            if (string.IsNullOrEmpty(value))
                continue;
            // the first set variable decides, as in POSIX; "C" / "POSIX" means no language
            return Normalize(value) ?? "en";
        }
        return "en";
    }

    /// <summary>The catalog shipped with the program (empty for English).</summary>
    public static IReadOnlyDictionary<string, string> LoadEmbedded(string language)
    {
        using var stream = typeof(Loc).Assembly.GetManifestResourceStream($"lang.{language}.json");
        return stream is null ? new Dictionary<string, string>() : Read(stream);
    }

    private static IReadOnlyDictionary<string, string> LoadFile(string path)
    {
        try
        {
            using var stream = File.OpenRead(path);
            return Read(stream);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return new Dictionary<string, string>();
        }
    }

    private static Dictionary<string, string> Read(Stream stream) =>
        JsonSerializer.Deserialize(stream, LocJson.Default.DictionaryStringString) ?? [];
}

[System.Text.Json.Serialization.JsonSerializable(typeof(Dictionary<string, string>))]
internal sealed partial class LocJson : System.Text.Json.Serialization.JsonSerializerContext;
