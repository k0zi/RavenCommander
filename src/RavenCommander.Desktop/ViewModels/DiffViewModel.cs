using RavenCommander.Core.Localization;
using System.Globalization;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using KD.Avalonia.Rice.Controls.Diffs;
using RavenCommander.Core;
using RavenCommander.Core.Locations;
using RavenCommander.Core.Providers;
using RavenCommander.Core.Text;

namespace RavenCommander.Desktop.ViewModels;

/// <summary>One side of a comparison: its file, text, format and the state on disk when loaded.</summary>
public sealed class DiffSide
{
    public required FileRef File { get; init; }
    public List<string> Lines { get; set; } = [];
    public TextFormat Format { get; set; } = new(new UTF8Encoding(false), false, LineEnding.Lf);
    public FileEntry? Stat { get; set; }
    public bool Modified { get; set; }
    public bool EndsWithNewline { get; set; } = true;
    public string Text => string.Join('\n', Lines) + (EndsWithNewline && Lines.Count > 0 ? "\n" : string.Empty);
}

/// <summary>A difference of two binary files: offset and the bytes there.</summary>
public sealed record ByteDifference(long Offset, int? Left, int? Right)
{
    public override string ToString() => string.Create(CultureInfo.InvariantCulture,
        $"0x{Offset:X8}: {(Left is { } l ? l.ToString("X2", CultureInfo.InvariantCulture) : "--")} ↔ {(Right is { } r ? r.ToString("X2", CultureInfo.InvariantCulture) : "--")}");
}

/// <summary>
/// S05: compares two files. Text is shown in the Rice diff view; a change block can be taken over in
/// either direction and saved. Before saving, both originals are checked again: a file changed by
/// someone else is not overwritten silently. Binary files get a list of differing bytes.
/// </summary>
[Requirement("S05")]
public sealed partial class DiffViewModel(ProviderRegistry providers) : ObservableObject
{
    public const int MaxByteDifferences = 1000;

    public DiffSide? Left { get; private set; }
    public DiffSide? Right { get; private set; }

    [ObservableProperty] public partial string LeftText { get; private set; } = string.Empty;
    [ObservableProperty] public partial string RightText { get; private set; } = string.Empty;
    [ObservableProperty] public partial bool IgnoreWhitespace { get; set; }
    [ObservableProperty] public partial bool IgnoreCase { get; set; }
    [ObservableProperty] public partial bool IsBinary { get; private set; }
    [ObservableProperty] public partial IReadOnlyList<ByteDifference> ByteDifferences { get; private set; } = [];
    [ObservableProperty] public partial string StatusText { get; set; } = string.Empty;

    public bool HasChanges => Left?.Modified == true || Right?.Modified == true;
    public string Title => Left is null || Right is null ? Loc.T("Compare") : $"{Left.File.Name.Display} ↔ {Right.File.Name.Display}";

    /// <summary>Asks before overwriting a changed original. Set by the window.</summary>
    public Func<string, string, Task<bool>> Confirm { get; set; } = (_, _) => Task.FromResult(false);

    partial void OnIgnoreCaseChanged(bool value) => UpdateTexts();

    public async Task OpenAsync(FileRef left, FileRef right, CancellationToken ct = default)
    {
        var a = await ReadAsync(left, ct);
        var b = await ReadAsync(right, ct);
        IsBinary = IsBinaryData(a.Data) || IsBinaryData(b.Data);
        Left = new DiffSide { File = left, Stat = a.Stat };
        Right = new DiffSide { File = right, Stat = b.Stat };
        if (IsBinary)
        {
            ByteDifferences = CompareBytes(a.Data, b.Data);
            StatusText = ByteDifferences.Count == 0
                ? Loc.T("The two files are byte-for-byte identical.")
                : string.Format(CultureInfo.CurrentCulture, Loc.T("{0}{1:N0} differing bytes"), ByteDifferences.Count >= MaxByteDifferences ? Loc.T("at least ") : string.Empty, ByteDifferences.Count);
        }
        else
        {
            Load(Left, a.Data);
            Load(Right, b.Data);
            UpdateTexts();
        }
        OnPropertyChanged(nameof(Title));
    }

    private static void Load(DiffSide side, byte[] data)
    {
        var (text, format) = TextDocument.Decode(data);
        side.Format = format;
        side.EndsWithNewline = text.EndsWith('\n');
        var lines = text.Split('\n').ToList();
        if (side.EndsWithNewline)
            lines.RemoveAt(lines.Count - 1); // a final line break does not start another line
        side.Lines = lines;
    }

    private async Task<(byte[] Data, FileEntry Stat)> ReadAsync(FileRef file, CancellationToken ct)
    {
        var provider = providers.Get(file.Parent);
        var stat = await provider.StatAsync(file.Parent, file.Name, ct);
        var stream = await provider.OpenReadAsync(file.Parent, file.Name, ct);
        await using var _ = stream;
        using var memory = new MemoryStream();
        await stream.CopyToAsync(memory, ct);
        return (memory.ToArray(), stat);
    }

    private static bool IsBinaryData(byte[] data) => data.AsSpan(0, Math.Min(data.Length, 8192)).Contains((byte)0);

    internal static IReadOnlyList<ByteDifference> CompareBytes(byte[] a, byte[] b)
    {
        var result = new List<ByteDifference>();
        var length = Math.Max(a.Length, b.Length);
        for (long i = 0; i < length && result.Count < MaxByteDifferences; i++)
        {
            int? x = i < a.Length ? a[i] : null;
            int? y = i < b.Length ? b[i] : null;
            if (x != y)
                result.Add(new ByteDifference(i, x, y));
        }
        return result;
    }

    /// <summary>The texts shown (case folded when asked); merges always use the original lines.</summary>
    private void UpdateTexts()
    {
        if (Left is null || Right is null || IsBinary)
            return;
        string Shown(DiffSide s) => IgnoreCase ? s.Text.ToLower(CultureInfo.CurrentCulture) : s.Text;
        LeftText = Shown(Left);
        RightText = Shown(Right);
        var doc = Document();
        StatusText = doc.IsIdentical
            ? Loc.T("No differences.")
            : string.Format(CultureInfo.CurrentCulture, Loc.T("{0:N0} differences · +{1:N0} −{2:N0} lines"), doc.ChangeCount, doc.AddedLines, doc.RemovedLines);
        OnPropertyChanged(nameof(HasChanges));
    }

    /// <summary>The difference of the shown texts (the one the view displays).</summary>
    public DiffDocument Document() => DiffDocument.Compute(LeftText, RightText, IgnoreWhitespace);

    public IReadOnlyList<DiffBlock> Changes() => [.. Document().Blocks.Where(b => b.IsChange)];

    /// <summary>Copies a change block from one side to the other (<paramref name="toRight"/>: left → right).</summary>
    public void Take(int changeIndex, bool toRight)
    {
        if (Left is null || Right is null)
            return;
        var changes = Changes();
        if (changeIndex < 0 || changeIndex >= changes.Count)
            return;
        var block = changes[changeIndex];
        if (toRight)
        {
            var lines = Left.Lines.GetRange(block.OldStart, block.OldCount);
            Right.Lines.RemoveRange(block.NewStart, block.NewCount);
            Right.Lines.InsertRange(block.NewStart, lines);
            Right.Modified = true;
        }
        else
        {
            var lines = Right.Lines.GetRange(block.NewStart, block.NewCount);
            Left.Lines.RemoveRange(block.OldStart, block.OldCount);
            Left.Lines.InsertRange(block.OldStart, lines);
            Left.Modified = true;
        }
        UpdateTexts();
    }

    /// <summary>Saves the modified sides; each original is compared with its loaded state first.</summary>
    public async Task<bool> SaveAsync(CancellationToken ct = default)
    {
        foreach (var side in new[] { Left, Right })
        {
            if (side is not { Modified: true })
                continue;
            var provider = providers.Get(side.File.Parent);
            var now = await provider.StatAsync(side.File.Parent, side.File.Name, ct);
            if (side.Stat is { } before && (now.Size != before.Size || now.Modified != before.Modified)
                && !await Confirm(Loc.T("External change"), Loc.F("“{0}” has changed since you opened it. Overwrite?", side.File.DisplayPath)))
            {
                StatusText = Loc.T("Save cancelled: the file changed in the meantime.");
                return false;
            }
            var data = TextDocument.Encode(side.Text, side.Format);
            var session = await provider.BeginWriteAsync(side.File.Parent, side.File.Name, new WriteOptions { Overwrite = true, Mode = now.Mode }, ct);
            await using (session)
            {
                await session.Stream.WriteAsync(data, ct);
                await session.CommitAsync(ct);
            }
            if (provider is IBatchingProvider batching)
                await batching.FlushAsync(side.File.Parent, ct);
            side.Stat = await provider.StatAsync(side.File.Parent, side.File.Name, ct);
            side.Modified = false;
        }
        StatusText = Loc.T("Saved.");
        OnPropertyChanged(nameof(HasChanges));
        return true;
    }
}
