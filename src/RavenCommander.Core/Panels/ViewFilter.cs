using RavenCommander.Core.Localization;
using RavenCommander.Core.Locations;

namespace RavenCommander.Core.Panels;

/// <summary>
/// P06: a lasting view filter of a panel (unlike the quick filter it survives navigation).
/// The mask selects the files shown (with "|" exclusions, e.g. "*.*|*.bak;*~"); directories stay
/// visible unless <see cref="OnlyFiles"/> hides them.
/// </summary>
[Requirement("P06")]
public sealed class ViewFilter(string? mask = null, bool onlyFiles = false)
{
    public static readonly ViewFilter All = new();

    public string? Mask { get; } = string.IsNullOrWhiteSpace(mask) ? null : mask.Trim();
    public bool OnlyFiles { get; } = onlyFiles;

    public bool IsAll => Mask is null && !OnlyFiles;

    private FileMask? _compiled;

    internal bool Matches(PanelItem item)
    {
        if (item.IsParentLink)
            return true;
        if (item.IsDirectoryLike)
            return !OnlyFiles;
        if (Mask is null)
            return true;
        _compiled ??= new FileMask(Mask);
        return _compiled.IsMatch(item.Name);
    }

    public override string ToString() =>
        IsAll ? "minden" : string.Join(", ", new[] { OnlyFiles ? Loc.T("files only") : null, Mask }.Where(s => s != null));
}

/// <summary>What a <see cref="ColorRule"/> applies to besides its mask.</summary>
public enum ColorRuleKind
{
    Any,
    File,
    Directory,
    Executable,
    SymbolicLink,
    BrokenLink,
}

/// <summary>P06: items matching the mask (and kind) are drawn in <see cref="Color"/> ("#RRGGBB").</summary>
public sealed record ColorRule(string Mask, string Color, ColorRuleKind Kind = ColorRuleKind.Any);

/// <summary>Ordered color rules: the first matching rule colors an item.</summary>
[Requirement("P06")]
public sealed class ColorRuleSet
{
    private readonly List<(ColorRule Rule, FileMask Mask)> _rules;

    public ColorRuleSet(IEnumerable<ColorRule> rules)
    {
        _rules = [.. rules.Select(r => (r, new FileMask(r.Mask)))];
    }

    public IReadOnlyList<ColorRule> Rules => [.. _rules.Select(r => r.Rule)];

    public static ColorRuleSet Default { get; } = new(
    [
        new ColorRule("*", "#D9534F", ColorRuleKind.BrokenLink),
        new ColorRule("*", "#2AA198", ColorRuleKind.SymbolicLink),
        new ColorRule("*", "#4E9A06", ColorRuleKind.Executable),
        new ColorRule("*.zip;*.tar;*.gz;*.tgz;*.bz2;*.xz;*.zst;*.7z;*.rar;*.deb;*.rpm;*.iso", "#B05FC9", ColorRuleKind.File),
        new ColorRule("*.png;*.jpg;*.jpeg;*.gif;*.webp;*.svg;*.bmp;*.tif;*.tiff", "#C08A1E", ColorRuleKind.File),
        new ColorRule("*.mp3;*.flac;*.ogg;*.wav;*.mp4;*.mkv;*.webm;*.avi;*.mov", "#D16D9E", ColorRuleKind.File),
        new ColorRule("*~;*.bak;*.tmp;*.swp;*.orig", "#8A8A8A", ColorRuleKind.File),
    ]);

    public string? ColorOf(PanelItem item)
    {
        if (item.IsParentLink)
            return null;
        foreach (var (rule, mask) in _rules)
            if (KindMatches(rule.Kind, item.Entry) && mask.IsMatch(item.Name))
                return rule.Color;
        return null;
    }

    private static bool KindMatches(ColorRuleKind kind, FileEntry e) => kind switch
    {
        ColorRuleKind.File => e.Kind == FileKind.File,
        ColorRuleKind.Directory => e.IsDirectoryLike,
        ColorRuleKind.Executable => e.Kind == FileKind.File && (e.Mode & 0x49) != 0,
        ColorRuleKind.SymbolicLink => e.IsSymbolicLink && !e.IsBrokenLink,
        ColorRuleKind.BrokenLink => e.IsBrokenLink,
        _ => true,
    };
}
