using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using RavenCommander.Core.Localization;

namespace RavenCommander.Core.Tests;

/// <summary>U04: the language of the program. Tests that change the process language run in one collection.</summary>
[Collection(LanguageCollection.Name)]
public sealed partial class LocalizationTests : IDisposable
{
    private readonly CultureInfo _culture = CultureInfo.CurrentCulture;
    private readonly CultureInfo _uiCulture = CultureInfo.CurrentUICulture;

    public void Dispose()
    {
        Loc.Initialize("en", setCulture: false);
        CultureInfo.CurrentCulture = _culture;
        CultureInfo.CurrentUICulture = _uiCulture;
    }

    [Theory, Requirement("U04")]
    [InlineData("hu_HU.UTF-8", null, null, "hu")]
    [InlineData("de_DE.UTF-8", null, null, "de")]
    [InlineData("pt_BR.UTF-8", null, null, "pt")]
    [InlineData("zh_CN.UTF-8", null, null, "zh-Hans")]
    [InlineData("zh_TW.UTF-8", null, null, "zh-Hans")]
    [InlineData("ja_JP.UTF-8", null, null, "ja")]
    [InlineData("fr_FR@euro", null, null, "fr")]
    [InlineData("ru_RU.UTF-8", null, null, "en")]
    [InlineData("C.UTF-8", null, null, "en")]
    [InlineData(null, null, null, "en")]
    [InlineData("hu_HU.UTF-8", "es_ES.UTF-8", null, "es")] // LC_MESSAGES wins over LANG
    [InlineData("hu_HU.UTF-8", "es_ES.UTF-8", "ja_JP.UTF-8", "ja")] // LC_ALL wins over both
    public void The_system_language_comes_from_the_locale(string? lang, string? messages, string? all, string expected)
    {
        var env = new Dictionary<string, string?> { ["LANG"] = lang, ["LC_MESSAGES"] = messages, ["LC_ALL"] = all };
        Assert.Equal(expected, Loc.ResolveSystemLanguage(n => env.GetValueOrDefault(n)));
    }

    [Theory, Requirement("U04")]
    [InlineData("en", 0, 1)]
    [InlineData("en", 1, 0)]
    [InlineData("en", 2, 1)]
    [InlineData("de", 1, 0)]
    [InlineData("fr", 0, 0)]
    [InlineData("fr", 1.5, 0)]
    [InlineData("fr", 2, 1)]
    [InlineData("hu", 5, 0)]
    [InlineData("ja", 5, 0)]
    public void Plural_forms_follow_the_language(string language, double count, int form) =>
        Assert.Equal(form, Loc.PluralIndex(language, count));

    [Fact, Requirement("U04")]
    public void Texts_are_translated_formatted_and_counted()
    {
        Loc.Initialize("en", setCulture: false);
        Assert.Equal("Copy", Loc.T("Copy"));
        Assert.Equal("1 byte", Loc.P("{0} byte|{0} bytes", 1, 1));
        Assert.Equal("3 bytes", Loc.P("{0} byte|{0} bytes", 3, 3));

        Loc.Initialize("hu", setCulture: false);
        Assert.Equal("hu", Loc.Language);
        Assert.Equal("Másolás", Loc.T("Copy"));
        Assert.Equal("3 bájt", Loc.P("{0} byte|{0} bytes", 3, 3));
        Assert.Equal("Not in any catalog", Loc.T("Not in any catalog"));

        Loc.Initialize("de", setCulture: true);
        Assert.Equal("de", CultureInfo.CurrentUICulture.Name);
        Assert.Equal("1.234", Loc.F("{0:N0}", 1234));
    }

    [Fact, Requirement("U04")]
    public void A_user_catalog_overrides_single_texts()
    {
        var dir = Directory.CreateTempSubdirectory("rc-lang-").FullName;
        try
        {
            Directory.CreateDirectory(Path.Combine(dir, "lang"));
            File.WriteAllText(Path.Combine(dir, "lang", "hu.json"), """{ "Copy": "Másol" }""");
            Loc.Initialize("hu", dir, setCulture: false);
            Assert.Equal("Másol", Loc.T("Copy"));
            Assert.Equal("Mozgatás", Loc.T("Move")); // the rest comes from the shipped catalog
            File.WriteAllText(Path.Combine(dir, "lang", "hu.json"), "not json");
            Loc.Initialize("hu", dir, setCulture: false);
            Assert.Equal("Másolás", Loc.T("Copy"));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact, Requirement("U04")]
    public void Unknown_or_automatic_languages_fall_back()
    {
        Assert.Null(Loc.Normalize(""));
        Assert.Null(Loc.Normalize("auto"));
        Assert.Null(Loc.Normalize("xx"));
        Assert.Equal("zh-Hans", Loc.Normalize("zh-Hans"));
        Assert.Equal(8, Loc.SupportedLanguages.Count);
    }

    // ---- catalog completeness ----

    private static string SourceRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "RavenCommander.slnx")))
            dir = dir.Parent;
        return Path.Combine(dir?.FullName ?? throw new DirectoryNotFoundException("repo root"), "src");
    }

    private const string Literal = "\"((?:[^\"\\\\]|\\\\.)*)\"";

    [GeneratedRegex(@"Loc\.(T|F|P)\(\s*" + Literal)]
    private static partial Regex LocCall();

    [GeneratedRegex(@"Add\(registry, [\w.]+, " + Literal)]
    private static partial Regex CommandTitle();

    [GeneratedRegex(@"\(""ui\.menu\.\w+"", " + Literal)]
    private static partial Regex MenuTitle();

    [GeneratedRegex(Literal)]
    private static partial Regex AnyLiteral();

    [GeneratedRegex(@"\{loc:T '([^']*)'\}")]
    private static partial Regex XamlText();

    [GeneratedRegex(@"\{\d+(?:[,:][^{}]*)?\}")]
    private static partial Regex Placeholder();

    [GeneratedRegex(@"""[^""\n]*[áéíóöőúüűÁÉÍÓÖŐÚÜŰ][^""\n]*""")]
    private static partial Regex HungarianLiteral();

    private static string Unescape(string s)
    {
        var sb = new StringBuilder();
        for (var i = 0; i < s.Length; i++)
        {
            if (s[i] != '\\' || i + 1 == s.Length)
            {
                sb.Append(s[i]);
                continue;
            }
            var c = s[++i];
            sb.Append(c switch { 'n' => '\n', 't' => '\t', 'r' => '\r', '0' => '\0', 'e' => '\x1b', _ => c });
        }
        return sb.ToString();
    }

    /// <summary>Every English text of the sources, with whether it is a plural ("one|other").</summary>
    internal static Dictionary<string, bool> SourceKeys()
    {
        var keys = new Dictionary<string, bool>(StringComparer.Ordinal);
        foreach (var file in Directory.EnumerateFiles(SourceRoot(), "*.*", SearchOption.AllDirectories))
        {
            if (file.Contains("/obj/", StringComparison.Ordinal) || file.Contains("/bin/", StringComparison.Ordinal))
                continue;
            if (file.EndsWith(".cs", StringComparison.Ordinal))
            {
                var text = File.ReadAllText(file);
                foreach (Match m in LocCall().Matches(text))
                    keys.TryAdd(Unescape(m.Groups[2].Value), m.Groups[1].Value == "P");
                foreach (var r in (Regex[])[CommandTitle(), MenuTitle()])
                    foreach (Match m in r.Matches(text))
                        keys.TryAdd(Unescape(m.Groups[1].Value), false);
                if (Path.GetFileName(file) == "DefaultRibbon.cs")
                    foreach (Match m in AnyLiteral().Matches(text))
                        if (m.Groups[1].Value != "-")
                            keys.TryAdd(Unescape(m.Groups[1].Value), false);
            }
            else if (file.EndsWith(".axaml", StringComparison.Ordinal))
            {
                foreach (Match m in XamlText().Matches(File.ReadAllText(file)))
                    keys.TryAdd(m.Groups[1].Value, false);
            }
        }
        return keys;
    }

    private static string[] Placeholders(string text) =>
        [.. Placeholder().Matches(text.Replace("{{", "", StringComparison.Ordinal).Replace("}}", "", StringComparison.Ordinal))
            .Select(m => m.Value).Distinct().Order(StringComparer.Ordinal)];

    public static TheoryData<string> Languages() => [.. Loc.SupportedLanguages.Select(l => l.Code).Where(c => c != "en")];

    [Theory, MemberData(nameof(Languages)), Requirement("U04")]
    public void Every_catalog_translates_every_text_of_the_program(string language)
    {
        var keys = SourceKeys();
        var catalog = Loc.LoadEmbedded(language);
        var problems = new List<string>();
        foreach (var (key, plural) in keys)
        {
            if (!catalog.TryGetValue(key, out var value))
            {
                problems.Add("missing: " + key);
                continue;
            }
            var forms = plural ? value.Split('|') : [value];
            if (plural && forms.Length != Loc.PluralFormCount(language))
                problems.Add($"plural forms ({forms.Length}): {key}");
            var expected = Placeholders(plural ? key.Split('|')[^1] : key);
            foreach (var form in forms)
                if (!expected.SequenceEqual(Placeholders(form)))
                    problems.Add($"placeholders: {key} → {form}");
        }
        problems.AddRange(catalog.Keys.Where(k => !keys.ContainsKey(k)).Select(k => "stale: " + k));
        Assert.True(problems.Count == 0, $"{language}.json:\n" + string.Join("\n", problems.Take(40)));
    }

    [Fact, Requirement("U04")]
    public void No_hungarian_text_is_left_in_the_sources()
    {
        var left = Directory.EnumerateFiles(SourceRoot(), "*.*", SearchOption.AllDirectories)
            .Where(f => (f.EndsWith(".cs", StringComparison.Ordinal) || f.EndsWith(".axaml", StringComparison.Ordinal))
                && !f.Contains("/obj/", StringComparison.Ordinal))
            .SelectMany(f => File.ReadLines(f).Select((line, i) => (f, i, line)))
            .Where(x => !x.line.TrimStart().StartsWith("//", StringComparison.Ordinal) && HungarianLiteral().IsMatch(x.line))
            .Select(x => $"{Path.GetFileName(x.f)}:{x.i + 1}: {x.line.Trim()}")
            .ToList();
        Assert.True(left.Count == 0, string.Join("\n", left));
    }
}

[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class LanguageCollection
{
    public const string Name = "Language";
}
