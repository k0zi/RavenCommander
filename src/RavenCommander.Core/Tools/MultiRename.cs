using RavenCommander.Core.Localization;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using RavenCommander.Core.Locations;
using RavenCommander.Core.Providers;

namespace RavenCommander.Core.Tools;

public enum NameCase
{
    Unchanged,
    Lower,
    Upper,
    /// <summary>First letter of every word upper case.</summary>
    Title,
}

/// <summary>
/// F07: a batch rename rule (Total Commander style). The name and extension masks are templates:
/// <list type="bullet">
/// <item>[N] name without extension, [N2-5] its characters 2–5, [N3] the 3rd, [N-2] the last two; [E] extension (same ranges)</item>
/// <item>[C] counter, [C:start:step:width] e.g. [C:1:1:3] → 001, 002…</item>
/// <item>[Y] [M] [D] [h] [m] [s] parts of the modification time, [d] = YYYYMMDD, [t] = hhmmss</item>
/// <item>[P] name of the parent directory, [[ and ]] literal brackets</item>
/// </list>
/// Then search/replace (plain or regex with $1) and the case change apply to the whole new name.
/// </summary>
public sealed record RenameRule
{
    public string NameMask { get; init; } = "[N]";
    public string ExtensionMask { get; init; } = "[E]";
    public string Search { get; init; } = string.Empty;
    public string Replace { get; init; } = string.Empty;
    public bool SearchIsRegex { get; init; }
    public bool SearchCaseSensitive { get; init; }
    public NameCase Case { get; init; }
    public int CounterStart { get; init; } = 1;
    public int CounterStep { get; init; } = 1;
    public int CounterWidth { get; init; } = 1;
    /// <summary>
    /// The new names given one by one (edited as a list in an editor): they replace the masks, search and case.
    /// Not saved in templates.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public IReadOnlyList<string>? ExplicitNames { get; init; }
}

/// <summary>One row of the preview: old and new name, and why it cannot be done (null when fine).</summary>
public sealed record RenameItem(FileRef Source, FileEntry Entry, FileName? NewName, string? Error)
{
    public bool Changes => Error is null && NewName is { } n && n != Source.Name;
}

/// <summary>A performed rename, for undo: in <see cref="Directory"/>, <see cref="From"/> became <see cref="To"/>.</summary>
public sealed record RenameStep(Location Directory, FileName From, FileName To);

/// <summary>
/// F07: previews and performs batch renames. Execution goes through temporary names first, so
/// swaps (a↔b) and cycles (a→b→c→a) work; on a failure the steps done so far are reverted.
/// </summary>
[Requirement("F07")]
public sealed partial class MultiRename(ProviderRegistry providers)
{
    /// <summary>The new names for <paramref name="items"/> in their order (the counter follows it).</summary>
    public static IReadOnlyList<RenameItem> Preview(IReadOnlyList<(FileRef Ref, FileEntry Entry)> items, RenameRule rule,
        Func<Location, IReadOnlySet<FileName>>? existingNames = null)
    {
        var result = new List<RenameItem>(items.Count);
        Regex? search = null;
        string? patternError = null;
        if (rule.Search.Length > 0)
        {
            try
            {
                search = new Regex(rule.SearchIsRegex ? rule.Search : Regex.Escape(rule.Search),
                    RegexOptions.CultureInvariant | (rule.SearchCaseSensitive ? RegexOptions.None : RegexOptions.IgnoreCase));
            }
            catch (ArgumentException ex)
            {
                patternError = ex.Message;
            }
        }
        if (rule.ExplicitNames is { } explicitNames && explicitNames.Count != items.Count)
            patternError = Loc.P("The name list has {0} line; expected {1}.|The name list has {0} lines; expected {1}.", explicitNames.Count, explicitNames.Count, items.Count);
        for (var i = 0; i < items.Count; i++)
        {
            var (reference, entry) = items[i];
            if (patternError != null)
            {
                result.Add(new RenameItem(reference, entry, null, patternError));
                continue;
            }
            string text;
            if (rule.ExplicitNames is { } names)
            {
                text = names[i];
                search = null;
            }
            else try
            {
                text = Build(reference, entry, rule, i);
            }
            catch (FormatException ex)
            {
                result.Add(new RenameItem(reference, entry, null, ex.Message));
                continue;
            }
            if (search != null)
                text = search.Replace(text, m => rule.SearchIsRegex ? m.Result(rule.Replace) : rule.Replace);
            if (rule.ExplicitNames is null)
                text = ApplyCase(text, rule.Case);
            string? error = null;
            if (text.Length == 0 || text is "." or "..")
                error = Loc.T("Empty or invalid name.");
            else if (text.Contains('/', StringComparison.Ordinal) || text.Contains('\0', StringComparison.Ordinal))
                error = Loc.T("The name cannot contain “/”.");
            var newName = error is null ? KeepRawWhenUnchanged(reference.Name, text) : (FileName?)null;
            result.Add(new RenameItem(reference, entry, newName, error));
        }
        // conflicts: two items to one name, or a name taken by a file that is not renamed away
        var groups = result.Where(r => r.Error is null).GroupBy(r => (r.Source.Parent, r.NewName!.Value));
        var conflicting = groups.Where(g => g.Count() > 1).SelectMany(g => g).ToHashSet();
        for (var i = 0; i < result.Count; i++)
        {
            var r = result[i];
            if (conflicting.Contains(r))
            {
                result[i] = r with { Error = Loc.T("Several items would get this name.") };
                continue;
            }
            if (r.Changes && existingNames != null)
            {
                var leaving = result.Where(x => x.Source.Parent == r.Source.Parent && x.Changes).Select(x => x.Source.Name).ToHashSet();
                if (existingNames(r.Source.Parent).Contains(r.NewName!.Value) && !leaving.Contains(r.NewName!.Value))
                    result[i] = r with { Error = Loc.T("An item with this name already exists.") };
            }
        }
        return result;
    }

    /// <summary>An unchanged display name keeps the original bytes (names that are not valid UTF-8).</summary>
    private static FileName KeepRawWhenUnchanged(FileName original, string text) =>
        text == original.Display ? original : FileName.FromString(text);

    private static string Build(FileRef reference, FileEntry entry, RenameRule rule, int index)
    {
        var display = reference.Name.Display;
        var ext = entry.IsDirectoryLike ? string.Empty : reference.Name.Extension;
        var name = ext.Length > 0 ? display[..^(ext.Length + 1)] : display;
        var context = new Context(name, ext, entry.Modified.ToLocalTime(), reference.Parent.Name?.Display ?? string.Empty, index, rule);
        var newName = Expand(rule.NameMask, context);
        var newExt = Expand(rule.ExtensionMask, context);
        return newExt.Length > 0 ? newName + "." + newExt : newName;
    }

    private sealed record Context(string Name, string Extension, DateTimeOffset Time, string Parent, int Index, RenameRule Rule);

    [GeneratedRegex(@"\[\[|\]\]|\[([A-Za-z])([^\]]*)\]")]
    private static partial Regex TokenRegex();

    private static string Expand(string mask, Context c) =>
        TokenRegex().Replace(mask, m =>
        {
            if (m.Value == "[[")
                return "[";
            if (m.Value == "]]")
                return "]";
            var code = m.Groups[1].Value;
            var arg = m.Groups[2].Value;
            var inv = CultureInfo.InvariantCulture;
            return code switch
            {
                "N" => Range(c.Name, arg),
                "E" => Range(c.Extension, arg),
                "P" => Range(c.Parent, arg),
                "C" => Counter(c, arg),
                "Y" => c.Time.ToString("yyyy", inv),
                "M" => c.Time.ToString("MM", inv),
                "D" => c.Time.ToString("dd", inv),
                "h" => c.Time.ToString("HH", inv),
                "m" => c.Time.ToString("mm", inv),
                "s" => c.Time.ToString("ss", inv),
                "d" => c.Time.ToString("yyyyMMdd", inv),
                "t" => c.Time.ToString("HHmmss", inv),
                _ => throw new FormatException(Loc.F("Unknown placeholder: {0}", m.Value)),
            };
        });

    /// <summary>"" whole, "3" 3rd char, "2-5" chars 2..5, "2-" from the 2nd, "-2" last two (1-based, clamped).</summary>
    private static string Range(string value, string arg)
    {
        if (arg.Length == 0)
            return value;
        var inv = CultureInfo.InvariantCulture;
        if (arg.StartsWith('-') && int.TryParse(arg[1..], NumberStyles.None, inv, out var last))
            return value[Math.Max(0, value.Length - last)..];
        var dash = arg.IndexOf('-', StringComparison.Ordinal);
        if (dash < 0)
            return int.TryParse(arg, NumberStyles.None, inv, out var one) && one >= 1 && one <= value.Length
                ? value[(one - 1)..one]
                : int.TryParse(arg, NumberStyles.None, inv, out _) ? string.Empty : throw new FormatException(Loc.F("Invalid range: {0}", arg));
        if (!int.TryParse(arg[..dash], NumberStyles.None, inv, out var from) || from < 1)
            throw new FormatException(Loc.F("Invalid range: {0}", arg));
        var to = dash == arg.Length - 1 ? value.Length
            : int.TryParse(arg[(dash + 1)..], NumberStyles.None, inv, out var t) ? t : throw new FormatException(Loc.F("Invalid range: {0}", arg));
        from = Math.Min(from, value.Length + 1);
        to = Math.Clamp(to, from - 1, value.Length);
        return value[(from - 1)..to];
    }

    private static string Counter(Context c, string arg)
    {
        int start = c.Rule.CounterStart, step = c.Rule.CounterStep, width = c.Rule.CounterWidth;
        if (arg.StartsWith(':'))
        {
            var parts = arg[1..].Split(':');
            int Part(int i, int fallback) => i < parts.Length && parts[i].Length > 0
                ? int.TryParse(parts[i], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var v) ? v : throw new FormatException(Loc.F("Invalid counter: [C{0}]", arg))
                : fallback;
            start = Part(0, start);
            step = Part(1, step);
            width = Part(2, width);
        }
        else if (arg.Length > 0)
        {
            throw new FormatException(Loc.F("Invalid counter: [C{0}]", arg));
        }
        return (start + c.Index * step).ToString(CultureInfo.InvariantCulture).PadLeft(width, '0');
    }

    private static string ApplyCase(string text, NameCase mode) => mode switch
    {
        NameCase.Lower => text.ToLower(CultureInfo.CurrentCulture),
        NameCase.Upper => text.ToUpper(CultureInfo.CurrentCulture),
        NameCase.Title => TitleCase(text),
        _ => text,
    };

    private static string TitleCase(string text)
    {
        var sb = new StringBuilder(text.Length);
        var start = true;
        foreach (var ch in text)
        {
            sb.Append(start ? char.ToUpper(ch, CultureInfo.CurrentCulture) : char.ToLower(ch, CultureInfo.CurrentCulture));
            start = !char.IsLetterOrDigit(ch);
        }
        return sb.ToString();
    }

    /// <summary>
    /// Performs the renames that change something. Every item first gets a temporary name, then its
    /// final one, so names freed and taken within the batch do not collide. Returns the steps (for undo);
    /// on failure everything done is reverted and the error is rethrown.
    /// </summary>
    public async Task<IReadOnlyList<RenameStep>> ExecuteAsync(IReadOnlyList<RenameItem> items, CancellationToken cancellationToken)
    {
        var work = items.Where(i => i.Changes).Select(i => new RenameStep(i.Source.Parent, i.Source.Name, i.NewName!.Value)).ToList();
        await RunAsync(work, cancellationToken).ConfigureAwait(false);
        return work;
    }

    /// <summary>Reverts the steps of an earlier <see cref="ExecuteAsync"/> (the same way, through temporary names).</summary>
    public Task UndoAsync(IReadOnlyList<RenameStep> steps, CancellationToken cancellationToken) =>
        RunAsync([.. steps.Select(s => new RenameStep(s.Directory, s.To, s.From))], cancellationToken);

    private async Task RunAsync(IReadOnlyList<RenameStep> steps, CancellationToken cancellationToken)
    {
        var tag = Guid.NewGuid().ToString("N")[..8];
        var done = new List<RenameStep>(); // actual renames, in order
        try
        {
            for (var i = 0; i < steps.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var temp = FileName.FromString($".rc-rename-{tag}-{i}");
                await Rename(new RenameStep(steps[i].Directory, steps[i].From, temp)).ConfigureAwait(false);
            }
            for (var i = 0; i < steps.Count; i++)
            {
                var temp = FileName.FromString($".rc-rename-{tag}-{i}");
                await Rename(new RenameStep(steps[i].Directory, temp, steps[i].To)).ConfigureAwait(false);
            }
        }
        catch
        {
            // undo in reverse: each step back to where it came from
            for (var i = done.Count - 1; i >= 0; i--)
            {
                var s = done[i];
                try
                {
                    await providers.Get(s.Directory).RenameAsync(s.Directory, s.To, s.Directory, s.From, overwrite: false, CancellationToken.None).ConfigureAwait(false);
                }
                catch (FileSystemException)
                {
                    // best effort; the temporary name stays visible to the user
                }
            }
            throw;
        }

        async Task Rename(RenameStep s)
        {
            await providers.Get(s.Directory).RenameAsync(s.Directory, s.From, s.Directory, s.To, overwrite: false, cancellationToken).ConfigureAwait(false);
            done.Add(s);
        }
    }
}
