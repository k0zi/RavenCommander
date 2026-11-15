using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace RavenCommander.Core.Text;

/// <summary>
/// V02: a simple HTML page as Markdown for the viewer: headings, paragraphs, lists, links, emphasis,
/// preformatted blocks and tables become Markdown; scripts, styles and unknown tags are dropped.
/// It is a reading aid, not a browser: layout and CSS are ignored.
/// </summary>
[Requirement("V02")]
public static partial class HtmlToMarkdown
{
    [GeneratedRegex(@"<!--.*?-->|<(script|style|head|noscript|template)\b.*?</\1\s*>", RegexOptions.Singleline | RegexOptions.IgnoreCase)]
    private static partial Regex Hidden();

    [GeneratedRegex(@"<(/?)([a-zA-Z][a-zA-Z0-9]*)([^>]*)>|([^<]+)|(<)", RegexOptions.Singleline)]
    private static partial Regex Token();

    [GeneratedRegex(@"\bhref\s*=\s*(?:""([^""]*)""|'([^']*)'|([^\s>]+))", RegexOptions.IgnoreCase)]
    private static partial Regex Href();

    [GeneratedRegex(@"\balt\s*=\s*(?:""([^""]*)""|'([^']*)')", RegexOptions.IgnoreCase)]
    private static partial Regex Alt();

    [GeneratedRegex(@"[ \t\r\n]+")]
    private static partial Regex Spaces();

    [GeneratedRegex(@"\n{3,}")]
    private static partial Regex BlankLines();

    public static string Convert(string html)
    {
        html = Hidden().Replace(html, "");
        var sb = new StringBuilder();
        var lists = new Stack<(bool Ordered, int Number)>();
        var links = new Stack<string?>();
        var pre = 0;
        var cellsInRow = 0;
        var headerRowDone = false;
        var rowIsHeader = false;

        void Block()
        {
            TrimLineEnd(sb);
            if (sb.Length > 0)
                sb.Append("\n\n");
        }

        void Line()
        {
            TrimLineEnd(sb);
            if (sb.Length > 0 && sb[^1] != '\n')
                sb.Append('\n');
        }

        foreach (Match m in Token().Matches(html))
        {
            if (m.Groups[4].Success || m.Groups[5].Success)
            {
                var text = WebUtility.HtmlDecode(m.Value);
                if (pre > 0)
                {
                    sb.Append(text);
                    continue;
                }
                text = Spaces().Replace(text, " ");
                if (sb.Length == 0 || sb[^1] is '\n' or ' ')
                    text = text.TrimStart();
                sb.Append(EscapeInline(text));
                continue;
            }
            var closing = m.Groups[1].Value == "/";
            var tag = m.Groups[2].Value.ToLowerInvariant();
            var attributes = m.Groups[3].Value;
            switch (tag)
            {
                case "h1" or "h2" or "h3" or "h4" or "h5" or "h6":
                    Block();
                    if (!closing)
                        sb.Append(new string('#', tag[1] - '0')).Append(' ');
                    break;
                case "p" or "div" or "section" or "article" or "header" or "footer" or "main" or "nav" or "blockquote" or "dl" or "figure":
                    Block();
                    break;
                case "br":
                    sb.Append(pre > 0 ? "\n" : "  \n");
                    break;
                case "hr":
                    Block();
                    sb.Append("---\n\n");
                    break;
                case "ul" or "ol":
                    if (closing)
                    {
                        if (lists.Count > 0)
                            lists.Pop();
                        if (lists.Count == 0)
                            Block();
                    }
                    else
                    {
                        Line();
                        lists.Push((tag == "ol", 0));
                    }
                    break;
                case "li":
                    if (closing)
                        break;
                    Line();
                    if (sb.Length > 0 && sb[^1] != '\n')
                        sb.Append('\n');
                    var depth = Math.Max(0, lists.Count - 1);
                    sb.Append(new string(' ', depth * 2));
                    if (lists.Count > 0 && lists.Peek().Ordered)
                    {
                        var (o, n) = lists.Pop();
                        lists.Push((o, n + 1));
                        sb.Append(n + 1).Append(". ");
                    }
                    else
                        sb.Append("- ");
                    break;
                case "dt":
                    if (!closing)
                        Line();
                    break;
                case "dd":
                    if (!closing)
                    {
                        Line();
                        sb.Append(": ");
                    }
                    break;
                case "strong" or "b":
                    sb.Append("**");
                    break;
                case "em" or "i":
                    sb.Append('*');
                    break;
                case "code" when pre == 0:
                    sb.Append('`');
                    break;
                case "pre":
                    if (closing)
                    {
                        pre = Math.Max(0, pre - 1);
                        Line();
                        sb.Append("```");
                        Block();
                    }
                    else
                    {
                        Block();
                        sb.Append("```\n");
                        pre++;
                    }
                    break;
                case "a":
                    if (closing)
                    {
                        if (links.Count > 0 && links.Pop() is { } target)
                            sb.Append("](").Append(target.Replace(" ", "%20", StringComparison.Ordinal)).Append(')');
                    }
                    else
                    {
                        var href = Href().Match(attributes);
                        var value = href.Success ? WebUtility.HtmlDecode(href.Groups[1].Success ? href.Groups[1].Value : href.Groups[2].Success ? href.Groups[2].Value : href.Groups[3].Value) : null;
                        links.Push(string.IsNullOrEmpty(value) ? null : value);
                        if (!string.IsNullOrEmpty(value))
                            sb.Append('[');
                    }
                    break;
                case "img" when !closing:
                    var alt = Alt().Match(attributes);
                    if (alt.Success)
                        sb.Append('[').Append(EscapeInline(WebUtility.HtmlDecode(alt.Groups[1].Success ? alt.Groups[1].Value : alt.Groups[2].Value))).Append(']');
                    break;
                case "table":
                    Block();
                    headerRowDone = false;
                    break;
                case "tr":
                    if (closing)
                    {
                        if (cellsInRow > 0)
                        {
                            sb.Append(" |\n");
                            if (!headerRowDone)
                            {
                                sb.Append('|').Append(string.Concat(Enumerable.Repeat(" --- |", cellsInRow))).Append('\n');
                                headerRowDone = true;
                            }
                        }
                    }
                    else
                    {
                        Line();
                        cellsInRow = 0;
                        rowIsHeader = false;
                    }
                    break;
                case "td" or "th":
                    if (!closing)
                    {
                        sb.Append(cellsInRow == 0 ? "| " : " | ");
                        cellsInRow++;
                        rowIsHeader |= tag == "th";
                    }
                    break;
            }
        }
        _ = rowIsHeader;
        var result = BlankLines().Replace(sb.ToString(), "\n\n").Trim();
        return result.Length == 0 ? result : result + "\n";
    }

    private static void TrimLineEnd(StringBuilder sb)
    {
        while (sb.Length > 0 && sb[^1] == ' ')
            sb.Length--;
    }

    /// <summary>Characters that would start Markdown syntax inside plain text.</summary>
    private static string EscapeInline(string text)
    {
        if (text.IndexOfAny(['*', '_', '`', '[', ']', '\\']) < 0)
            return text;
        var sb = new StringBuilder(text.Length + 8);
        foreach (var c in text)
        {
            if (c is '*' or '_' or '`' or '[' or ']' or '\\')
                sb.Append('\\');
            sb.Append(c);
        }
        return sb.ToString();
    }
}
