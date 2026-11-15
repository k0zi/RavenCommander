using RavenCommander.Core.Localization;
using System.Text.RegularExpressions;
using RavenCommander.Core.Locations;

namespace RavenCommander.Core.Search;

/// <summary>What kinds of entries a search returns.</summary>
public enum SearchKinds
{
    FilesAndDirectories,
    Files,
    Directories,
}

/// <summary>How <see cref="ContentQuery.Text"/> is matched in the file data (S02).</summary>
public enum ContentMode
{
    /// <summary>Plain text, in the given encoding.</summary>
    Text,
    /// <summary>Plain text bounded by non-word characters.</summary>
    WholeWord,
    /// <summary>A .NET regular expression, applied per line.</summary>
    Regex,
    /// <summary>Hex bytes, e.g. "4D 5A 90 00" (spaces optional).</summary>
    Hex,
}

/// <summary>S02: text inside the files.</summary>
public sealed record ContentQuery(string Text, ContentMode Mode = ContentMode.Text)
{
    public bool CaseSensitive { get; init; }
    /// <summary>Encoding of the files' text (web name, e.g. "utf-8", "iso-8859-2", "utf-16").</summary>
    public string Encoding { get; init; } = "utf-8";
    /// <summary>Files that do NOT contain the text.</summary>
    public bool Invert { get; init; }
}

/// <summary>
/// S01: a file search. Roots are walked recursively (or <see cref="Files"/> are checked: search in
/// results); every condition that is set must hold. Symbolic links are not followed unless asked.
/// </summary>
[Requirement("S01")]
public sealed record SearchQuery
{
    public IReadOnlyList<Location> Roots { get; init; } = [];
    /// <summary>Instead of walking roots: exactly these entries (refining earlier results).</summary>
    public IReadOnlyList<FileRef>? Files { get; init; }
    /// <summary>Name mask ("*.cs;*.axaml|obj*") or, with <see cref="NameIsRegex"/>, a regular expression.</summary>
    public string NamePattern { get; init; } = "*";
    public bool NameIsRegex { get; init; }
    public bool NameCaseSensitive { get; init; }
    /// <summary>Directory names not entered (mask, e.g. ".git;node_modules;bin;obj").</summary>
    public string? ExcludeDirectories { get; init; }
    /// <summary>Levels below the roots: 0 searches only the roots themselves; null is unlimited.</summary>
    public int? MaxDepth { get; init; }
    public bool IncludeHidden { get; init; } = true;
    public bool FollowLinks { get; init; }
    public SearchKinds Kinds { get; init; } = SearchKinds.FilesAndDirectories;
    public long? MinSize { get; init; }
    public long? MaxSize { get; init; }
    public DateTimeOffset? ModifiedAfter { get; init; }
    public DateTimeOffset? ModifiedBefore { get; init; }
    /// <summary>Permission bits that must all be set (e.g. 0x49: executable by someone... any of them use <see cref="AnyModeBits"/>).</summary>
    public uint AllModeBits { get; init; }
    public uint AnyModeBits { get; init; }
    public ContentQuery? Content { get; init; }

    /// <summary>Checks the patterns once; returns an error text for the user, or null.</summary>
    public string? Validate()
    {
        try
        {
            if (NameIsRegex)
                _ = new Regex(NamePattern);
            if (Content is { Mode: ContentMode.Regex } c)
                _ = new Regex(c.Text);
            if (Content is { Mode: ContentMode.Hex } h)
                _ = ContentMatcher.ParseHex(h.Text);
            if (Content is { Mode: not ContentMode.Hex } t)
                _ = Text.TextEncodings.Get(t.Encoding);
            if (Content is { Text.Length: 0 })
                return Loc.T("Empty search text.");
        }
        catch (ArgumentException ex)
        {
            return ex.Message;
        }
        return Roots.Count == 0 && Files is null ? Loc.T("No search location given.") : null;
    }
}

/// <summary>One found entry; for a content search the first matching line (text modes) or byte offset (hex).</summary>
public sealed record SearchHit(FileRef File, FileEntry Entry, int? LineNumber = null, string? LineText = null, long? ByteOffset = null);
