using System.Text;
using System.Text.RegularExpressions;
using RavenCommander.Core.Locations;

namespace RavenCommander.Core.Panels;

/// <summary>
/// File name masks for selection and filters (P06, P07): patterns separated by ';' (or ','),
/// with '*', '?' and [set]; the part after '|' excludes. "*.*" matches every name, including
/// names without a dot. Matching is on the display name, case-insensitive by default.
/// Examples: "*.txt;*.md", "*.*|*.bak", "report-??.csv".
/// </summary>
[Requirement("P07")]
public sealed class FileMask
{
    private readonly Regex[] _include;
    private readonly Regex[] _exclude;

    public FileMask(string text, bool caseSensitive = false)
    {
        Text = text;
        var bar = text.IndexOf('|', StringComparison.Ordinal);
        var include = bar < 0 ? text : text[..bar];
        var exclude = bar < 0 ? string.Empty : text[(bar + 1)..];
        var options = RegexOptions.CultureInvariant | (caseSensitive ? RegexOptions.None : RegexOptions.IgnoreCase);
        _include = Parse(include, options);
        _exclude = Parse(exclude, options);
        if (_include.Length == 0 && bar >= 0)
            _include = [ToRegex("*", options)]; // "|*.bak" means everything except
    }

    public string Text { get; }

    public static readonly FileMask All = new("*");

    public bool IsMatch(FileName name) => IsMatch(name.Display);

    public bool IsMatch(string name) =>
        _include.Any(r => r.IsMatch(name)) && !_exclude.Any(r => r.IsMatch(name));

    private static Regex[] Parse(string patterns, RegexOptions options) =>
        [.. patterns.Split([';', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(p => ToRegex(p, options))];

    private static Regex ToRegex(string pattern, RegexOptions options)
    {
        if (pattern == "*.*")
            pattern = "*";
        var sb = new StringBuilder("^");
        for (var i = 0; i < pattern.Length; i++)
        {
            var c = pattern[i];
            switch (c)
            {
                case '*':
                    sb.Append(".*");
                    break;
                case '?':
                    sb.Append('.');
                    break;
                case '[':
                    var end = pattern.IndexOf(']', i + 1);
                    if (end > i + 1)
                    {
                        var set = pattern[(i + 1)..end];
                        sb.Append('[');
                        if (set[0] == '!')
                        {
                            sb.Append('^');
                            set = set[1..];
                        }
                        sb.Append(set.Replace(@"\", @"\\", StringComparison.Ordinal).Replace("[", @"\[", StringComparison.Ordinal)).Append(']');
                        i = end;
                    }
                    else
                    {
                        sb.Append(@"\[");
                    }
                    break;
                default:
                    sb.Append(Regex.Escape(c.ToString()));
                    break;
            }
        }
        sb.Append('$');
        return new Regex(sb.ToString(), options | RegexOptions.Singleline);
    }
}
