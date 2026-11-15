using RavenCommander.Core.Localization;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using RavenCommander.Core;
using RavenCommander.Core.Locations;
using RavenCommander.Core.Providers;
using RavenCommander.Core.Text;
using RavenCommander.Desktop.Services;

namespace RavenCommander.Desktop.ViewModels;

/// <summary>A recorded editing action (keyboard macro).</summary>
public sealed record MacroStep(string? Text, bool Backspace = false);

/// <summary>One open file of the editor.</summary>
public sealed partial class EditorDocument : ObservableObject
{
    public EditorDocument(FileRef? file, string text, TextFormat format, FileEntry? stat)
    {
        File = file;
        _savedText = text;
        Text = text;
        Format = format;
        Stat = stat;
    }

    private string _savedText;

    public FileRef? File { get; internal set; }
    public TextFormat Format { get; internal set; }
    /// <summary>The file as it was when loaded or last saved (to notice changes made by others).</summary>
    public FileEntry? Stat { get; internal set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsModified), nameof(Title))]
    public partial string Text { get; set; }

    [ObservableProperty] public partial int CaretIndex { get; set; }
    [ObservableProperty] public partial int SelectionStart { get; set; }
    [ObservableProperty] public partial int SelectionEnd { get; set; }
    [ObservableProperty] public partial bool Overwrite { get; set; }

    public bool IsModified => Text != _savedText;
    public string Title => (File?.Name.Display ?? Loc.T("Untitled")) + (IsModified ? " ●" : string.Empty);
    public SortedSet<int> Bookmarks { get; } = [];

    /// <summary>Syntax colors by extension (the names the Rice code editor knows).</summary>
    public string? Language => File?.Name.Extension.ToLowerInvariant() switch
    {
        "cs" => "csharp",
        "js" or "mjs" => "javascript",
        "ts" => "typescript",
        "py" => "python",
        "sh" or "bash" => "bash",
        "json" => "json",
        "xml" or "axaml" or "xaml" or "csproj" or "props" or "targets" => "xml",
        "html" or "htm" => "html",
        "css" => "css",
        "md" => "markdown",
        "yml" or "yaml" => "yaml",
        "c" or "h" => "c",
        "cpp" or "hpp" or "cc" => "cpp",
        "rs" => "rust",
        "go" => "go",
        "java" => "java",
        "sql" => "sql",
        "ini" or "conf" or "desktop" => "ini",
        _ => null,
    };

    internal void MarkSaved()
    {
        _savedText = Text;
        OnPropertyChanged(nameof(IsModified));
        OnPropertyChanged(nameof(Title));
    }

    public int CurrentLine => EditorText.Position(Text, CaretIndex).Line;
}

/// <summary>
/// V03/V04: the internal editor (F4): several documents, kept encoding and line ending, search and replace,
/// bookmarks, bracket match, word completion, ctags, keyboard macros, external filters, paragraph wrap and
/// a chosen save strategy that re-checks the file on disk before writing.
/// </summary>
[Requirement("V03"), Requirement("V04")]
public sealed partial class EditorViewModel(ProviderRegistry providers, SettingsStore settings) : ObservableObject
{
    /// <summary>Files larger than this are refused (the editor keeps the whole text in memory).</summary>
    public const long MaxSize = 32L << 20;

    public ObservableCollection<EditorDocument> Documents { get; } = [];

    [ObservableProperty] public partial EditorDocument? Current { get; set; }
    [ObservableProperty] public partial string FindText { get; set; } = string.Empty;
    [ObservableProperty] public partial string ReplaceText { get; set; } = string.Empty;
    [ObservableProperty] public partial bool FindRegex { get; set; }
    [ObservableProperty] public partial bool FindCaseSensitive { get; set; }
    [ObservableProperty] public partial bool FindWholeWord { get; set; }
    [ObservableProperty] public partial bool IsFindBarVisible { get; set; }
    [ObservableProperty] public partial string StatusText { get; set; } = string.Empty;
    [ObservableProperty] public partial bool IsRecording { get; private set; }

    public SaveStrategy SaveStrategy { get; set; } = settings.App.SaveStrategy;
    public List<MacroStep> Macro { get; private set; } = [];
    private List<MacroStep>? _recording;

    /// <summary>Asks the user (external changes, encoding loss). Set by the window; tests answer directly.</summary>
    public Func<string, string, Task<bool>> Confirm { get; set; } = (_, _) => Task.FromResult(false);

    // ---- open, new, save ----

    public async Task<EditorDocument> OpenAsync(FileRef file, string? encoding = null, CancellationToken ct = default)
    {
        if (Documents.FirstOrDefault(d => d.File == file) is { } open)
        {
            Current = open;
            return open;
        }
        var provider = providers.Get(file.Parent);
        var stat = await provider.StatAsync(file.Parent, file.Name, ct);
        if (stat.Size > MaxSize)
            throw new FileSystemException(FileSystemError.NotSupported,
                string.Format(CultureInfo.CurrentCulture, Loc.T("The file is too large for the internal editor ({0}); use the viewer or an external editor."), PanelViewModel.FormatSize(stat.Size)));
        var bytes = await ReadAsync(file, ct);
        var (text, format) = TextDocument.Decode(bytes, encoding);
        var doc = new EditorDocument(file, text, format, stat);
        Documents.Add(doc);
        Current = doc;
        UpdateStatus();
        return doc;
    }

    /// <summary>A new, empty file (Shift+F4); it is created on the first save.</summary>
    public EditorDocument New(FileRef file)
    {
        var doc = new EditorDocument(file, string.Empty, new TextFormat(new UTF8Encoding(false), false, LineEnding.Lf), null);
        Documents.Add(doc);
        Current = doc;
        return doc;
    }

    private async Task<byte[]> ReadAsync(FileRef file, CancellationToken ct)
    {
        var stream = await providers.Get(file.Parent).OpenReadAsync(file.Parent, file.Name, ct);
        await using var _ = stream;
        using var memory = new MemoryStream();
        await stream.CopyToAsync(memory, ct);
        return memory.ToArray();
    }

    /// <summary>Reopens the current file with another encoding (unsaved changes are lost, after asking).</summary>
    public async Task ReloadWithEncodingAsync(string encoding)
    {
        if (Current is not { File: { } file } doc)
            return;
        if (doc.IsModified && !await Confirm(Loc.T("Reload"), Loc.T("Unsaved changes will be lost. Continue?")))
            return;
        var (text, format) = TextDocument.Decode(await ReadAsync(file, CancellationToken.None), encoding);
        doc.Text = text;
        doc.Format = format;
        doc.MarkSaved();
        UpdateStatus();
    }

    /// <summary>Changes how the current file will be saved (encoding, BOM, line ending).</summary>
    public void SetFormat(TextFormat format)
    {
        if (Current is { } doc)
        {
            doc.Format = format;
            UpdateStatus();
        }
    }

    /// <summary>
    /// Saves with <see cref="SaveStrategy"/>. Before writing, the file on disk is compared with the state it
    /// was loaded in; a change by someone else needs confirmation. Characters the encoding cannot store too.
    /// </summary>
    public async Task<bool> SaveAsync(EditorDocument? document = null, CancellationToken ct = default)
    {
        var doc = document ?? Current;
        if (doc?.File is not { } file)
            return false;
        if (!TextDocument.CanEncode(doc.Text, doc.Format.Encoding)
            && !await Confirm(Loc.T("Encoding"), Loc.F("The text contains characters that the {0} encoding cannot store; they will become “?”. Save anyway?", doc.Format.Encoding.WebName)))
            return false;
        var provider = providers.Get(file.Parent);
        FileEntry? onDisk = null;
        try
        {
            onDisk = await provider.StatAsync(file.Parent, file.Name, ct);
        }
        catch (FileSystemException ex) when (ex.Error == FileSystemError.NotFound)
        {
        }
        if (doc.Stat is { } before && onDisk is { } now && (now.Size != before.Size || now.Modified != before.Modified)
            && !await Confirm(Loc.T("External change"), Loc.F("“{0}” has changed on disk since you opened it. Overwrite the other version?", file.Name.Display)))
            return false;
        if (doc.Stat is not null && onDisk is null
            && !await Confirm(Loc.T("Deleted file"), Loc.F("“{0}” was deleted in the meantime. Recreate it?", file.Name.Display)))
            return false;

        // a symbolic link is saved through: its target changes, the link stays
        var target = file;
        if (onDisk is { IsSymbolicLink: true, LinkTarget: { } link } && file.Parent.Provider == ProviderId.Local)
        {
            var resolved = Core.Search.FileSearch.ResolveLinkPath(file.Parent, link);
            if (resolved is { Parent: { } p, Name: { } n })
            {
                target = new FileRef(p, n);
                onDisk = await provider.StatAsync(p, n, ct);
            }
        }
        var data = TextDocument.Encode(doc.Text, doc.Format);
        var strategy = SaveStrategy;
        if (strategy == SaveStrategy.InPlace && (onDisk is null || target.Parent.Provider != ProviderId.Local))
            strategy = SaveStrategy.TempAndRename;
        switch (strategy)
        {
            case SaveStrategy.InPlace:
                await WriteInPlaceAsync(target, data, ct);
                break;
            case SaveStrategy.Backup when onDisk != null:
                var backup = FileName.FromString(target.Name.Display + "~");
                await provider.RenameAsync(target.Parent, target.Name, target.Parent, backup, overwrite: true, ct);
                try
                {
                    await WriteAtomicAsync(target, data, onDisk, ct);
                }
                catch
                {
                    await provider.RenameAsync(target.Parent, backup, target.Parent, target.Name, overwrite: false, CancellationToken.None);
                    throw;
                }
                break;
            default:
                await WriteAtomicAsync(target, data, onDisk, ct);
                break;
        }
        if (providers.Get(target.Parent) is IBatchingProvider batching)
            await batching.FlushAsync(target.Parent, ct); // a file inside an archive: the archive is rewritten now
        doc.Stat = await provider.StatAsync(file.Parent, file.Name, ct);
        doc.MarkSaved();
        StatusText = string.Format(CultureInfo.CurrentCulture, Loc.T("Saved: {0} ({1}){2}"), file.Name.Display, doc.Format.Describe(),
            strategy == SaveStrategy.TempAndRename && onDisk is { LinkCount: > 1 } ? Loc.T(" · new inode: hard links were split") : string.Empty);
        return true;
    }

    private async Task WriteAtomicAsync(FileRef target, byte[] data, FileEntry? existing, CancellationToken ct)
    {
        var provider = providers.Get(target.Parent);
        var session = await provider.BeginWriteAsync(target.Parent, target.Name,
            new WriteOptions { Overwrite = true, Mode = existing?.Mode }, ct);
        await using (session)
        {
            await session.Stream.WriteAsync(data, ct);
            await session.CommitAsync(ct);
        }
        // keep the owner and group when we may (the new inode is ours)
        if (existing != null)
        {
            try
            {
                await provider.SetMetadataAsync(target.Parent, target.Name, new MetadataChange { Uid = existing.Uid, Gid = existing.Gid, Mode = existing.Mode }, ct);
            }
            catch (FileSystemException)
            {
            }
        }
    }

    private static async Task WriteInPlaceAsync(FileRef target, byte[] data, CancellationToken ct)
    {
        await using var stream = new FileStream(target.DisplayPath, FileMode.Open, FileAccess.Write, FileShare.ReadWrite);
        stream.SetLength(0);
        await stream.WriteAsync(data, ct);
        await stream.FlushAsync(ct);
        stream.Flush(flushToDisk: true);
    }

    public async Task<bool> SaveAsAsync(FileRef file)
    {
        if (Current is not { } doc)
            return false;
        doc.File = file;
        doc.Stat = null;
        OnPropertyChanged(nameof(Current));
        return await SaveAsync(doc);
    }

    /// <summary>Closes a document; a modified one only after confirmation.</summary>
    public async Task<bool> CloseAsync(EditorDocument doc)
    {
        if (doc.IsModified && !await Confirm(Loc.T("Close"), Loc.F("“{0}” has been modified. Close without saving?", doc.File?.Name.Display)))
            return false;
        var index = Documents.IndexOf(doc);
        Documents.Remove(doc);
        Current = Documents.Count == 0 ? null : Documents[Math.Min(index, Documents.Count - 1)];
        return true;
    }

    // ---- navigation ----

    public void GoToLine(int line)
    {
        if (Current is not { } doc)
            return;
        var index = EditorText.LineStartIndex(doc.Text, line);
        Select(index, index);
    }

    private void Select(int start, int end)
    {
        if (Current is not { } doc)
            return;
        doc.SelectionStart = start;
        doc.SelectionEnd = end;
        doc.CaretIndex = end;
        UpdateStatus();
    }

    public void UpdateStatus()
    {
        if (Current is not { } doc)
        {
            StatusText = string.Empty;
            return;
        }
        var (line, column) = EditorText.Position(doc.Text, doc.CaretIndex);
        StatusText = string.Format(CultureInfo.CurrentCulture, "{0}:{1} · {2} · {3}{4}{5}", line, column, doc.Format.Describe(),
            doc.Overwrite ? Loc.T("overwrite") : Loc.T("insert"), IsRecording ? Loc.T(" · recording macro") : string.Empty,
            doc.Bookmarks.Count > 0 ? string.Format(CultureInfo.CurrentCulture, Loc.T(" · {0} bookmarks"), doc.Bookmarks.Count) : string.Empty);
    }

    // ---- find and replace ----

    public bool FindNext(bool backward = false)
    {
        if (Current is not { } doc || FindText.Length == 0)
            return false;
        try
        {
            var from = backward ? Math.Min(doc.SelectionStart, doc.SelectionEnd) : Math.Max(doc.SelectionStart, doc.SelectionEnd);
            if (EditorText.FindNext(doc.Text, FindText, from, FindRegex, FindCaseSensitive, FindWholeWord, backward) is not { } hit)
            {
                StatusText = Loc.T("No matches.");
                return false;
            }
            Select(hit.Index, hit.Index + hit.Length);
            return true;
        }
        catch (ArgumentException ex)
        {
            StatusText = ex.Message;
            return false;
        }
    }

    /// <summary>Replaces the selected match (if it is one) and finds the next.</summary>
    public bool ReplaceNext()
    {
        if (Current is not { } doc)
            return false;
        var start = Math.Min(doc.SelectionStart, doc.SelectionEnd);
        var length = Math.Abs(doc.SelectionEnd - doc.SelectionStart);
        if (length > 0)
        {
            var selected = doc.Text.Substring(start, length);
            var (replaced, count) = EditorText.ReplaceAll(selected, FindText, ReplaceText, FindRegex, FindCaseSensitive, FindWholeWord);
            if (count == 1 && EditorText.FindNext(selected, FindText, 0, FindRegex, FindCaseSensitive, FindWholeWord) is { Index: 0 } m && m.Length == length)
            {
                doc.Text = doc.Text[..start] + replaced + doc.Text[(start + length)..];
                Select(start + replaced.Length, start + replaced.Length);
            }
        }
        return FindNext();
    }

    public int ReplaceAll()
    {
        if (Current is not { } doc || FindText.Length == 0)
            return 0;
        try
        {
            var (text, count) = EditorText.ReplaceAll(doc.Text, FindText, ReplaceText, FindRegex, FindCaseSensitive, FindWholeWord);
            doc.Text = text;
            StatusText = string.Format(CultureInfo.CurrentCulture, Loc.T("{0:N0} replacements."), count);
            return count;
        }
        catch (ArgumentException ex)
        {
            StatusText = ex.Message;
            return 0;
        }
    }

    // ---- bookmarks, brackets, completion ----

    public void ToggleBookmark()
    {
        if (Current is not { } doc)
            return;
        var line = doc.CurrentLine;
        if (!doc.Bookmarks.Remove(line))
            doc.Bookmarks.Add(line);
        UpdateStatus();
    }

    public void NextBookmark()
    {
        if (Current is not { } doc || doc.Bookmarks.Count == 0)
            return;
        var line = doc.CurrentLine;
        GoToLine(doc.Bookmarks.FirstOrDefault(b => b > line, doc.Bookmarks.Min));
    }

    public bool JumpToMatchingBracket()
    {
        if (Current is not { } doc)
            return false;
        var match = EditorText.MatchingBracket(doc.Text, doc.CaretIndex);
        if (match < 0)
            return false;
        Select(match, match);
        return true;
    }

    public IReadOnlyList<string> CompletionsAtCaret() =>
        Current is { } doc ? EditorText.Completions(doc.Text, EditorText.WordBefore(doc.Text, doc.CaretIndex)) : [];

    public void Complete(string word)
    {
        if (Current is not { } doc)
            return;
        var prefix = EditorText.WordBefore(doc.Text, doc.CaretIndex);
        Insert(word[prefix.Length..]);
    }

    /// <summary>Types text at the caret (replacing the selection; in overwrite mode the characters after the caret).</summary>
    public void Insert(string text)
    {
        if (Current is not { } doc)
            return;
        var start = Math.Min(doc.SelectionStart, doc.SelectionEnd);
        var end = Math.Max(doc.SelectionStart, doc.SelectionEnd);
        if (start == end)
            start = end = doc.CaretIndex;
        if (doc.Overwrite && start == end)
        {
            var lineEnd = doc.Text.IndexOf('\n', start);
            if (lineEnd < 0)
                lineEnd = doc.Text.Length;
            end = Math.Min(lineEnd, start + text.Length);
        }
        doc.Text = doc.Text[..start] + text + doc.Text[end..];
        Select(start + text.Length, start + text.Length);
        _recording?.Add(new MacroStep(text));
    }

    public void Backspace()
    {
        if (Current is not { } doc)
            return;
        var start = Math.Min(doc.SelectionStart, doc.SelectionEnd);
        var end = Math.Max(doc.SelectionStart, doc.SelectionEnd);
        if (start == end)
        {
            if (doc.CaretIndex == 0)
                return;
            start = doc.CaretIndex - 1;
            end = doc.CaretIndex;
        }
        doc.Text = doc.Text[..start] + doc.Text[end..];
        Select(start, start);
        _recording?.Add(new MacroStep(null, Backspace: true));
    }

    // ---- macros ----

    /// <summary>Starts recording typed text, or stops and keeps the recording.</summary>
    public void ToggleRecording()
    {
        if (_recording is null)
        {
            _recording = [];
            IsRecording = true;
        }
        else
        {
            Macro = _recording;
            _recording = null;
            IsRecording = false;
        }
        UpdateStatus();
    }

    /// <summary>Records what the view typed (the text box handles the typing itself).</summary>
    public void RecordTyped(string text) => _recording?.Add(new MacroStep(text));

    public void RecordBackspace() => _recording?.Add(new MacroStep(null, Backspace: true));

    public void PlayMacro(int times = 1)
    {
        var steps = Macro.ToList();
        for (var i = 0; i < times; i++)
            foreach (var step in steps)
            {
                if (step.Backspace)
                    Backspace();
                else if (step.Text != null)
                    Insert(step.Text);
            }
    }

    // ---- filter, wrap ----

    /// <summary>Pipes the selection (or the whole text) through a command (no shell; "sort", "tr a-z A-Z", "jq .").</summary>
    public async Task FilterAsync(string command, CancellationToken ct = default)
    {
        if (Current is not { } doc)
            return;
        var start = Math.Min(doc.SelectionStart, doc.SelectionEnd);
        var end = Math.Max(doc.SelectionStart, doc.SelectionEnd);
        if (start == end)
            (start, end) = (0, doc.Text.Length);
        var words = Linux.Platform.DesktopApps.SplitExec(command);
        if (words.Count == 0)
            return;
        var psi = new ProcessStartInfo(words[0])
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            StandardInputEncoding = new UTF8Encoding(false),
            StandardOutputEncoding = Encoding.UTF8,
            WorkingDirectory = doc.File?.Parent.DisplayPath ?? Environment.CurrentDirectory,
        };
        foreach (var w in words.Skip(1))
            psi.ArgumentList.Add(w);
        using var process = Process.Start(psi) ?? throw new IOException(Loc.F("Cannot start: {0}", command));
        var output = process.StandardOutput.ReadToEndAsync(ct);
        var errors = process.StandardError.ReadToEndAsync(ct);
        await process.StandardInput.WriteAsync(doc.Text.AsMemory(start, end - start), ct);
        process.StandardInput.Close();
        await process.WaitForExitAsync(ct);
        var result = await output;
        if (process.ExitCode != 0)
            throw new IOException($"{command} ({process.ExitCode}): {(await errors).Trim()}");
        doc.Text = doc.Text[..start] + result + doc.Text[end..];
        Select(start, start + result.Length);
    }

    /// <summary>Re-wraps the selected paragraphs (or the one at the caret) to <paramref name="width"/> columns.</summary>
    public void WrapParagraph(int width = 78)
    {
        if (Current is not { } doc)
            return;
        var start = Math.Min(doc.SelectionStart, doc.SelectionEnd);
        var end = Math.Max(doc.SelectionStart, doc.SelectionEnd);
        if (start == end)
        {
            // the paragraph around the caret: between empty lines
            var text = doc.Text;
            start = text.LastIndexOf("\n\n", Math.Max(0, doc.CaretIndex - 1), StringComparison.Ordinal);
            start = start < 0 ? 0 : start + 2;
            end = text.IndexOf("\n\n", doc.CaretIndex, StringComparison.Ordinal);
            if (end < 0)
                end = text.TrimEnd('\n').Length;
        }
        var wrapped = EditorText.WrapParagraphs(doc.Text[start..end], width);
        doc.Text = doc.Text[..start] + wrapped + doc.Text[end..];
        Select(start, start + wrapped.Length);
    }

    // ---- ctags ----

    /// <summary>
    /// Jumps to the definition of the word at the caret using the nearest "tags" file above the document;
    /// opens the file when needed. Returns false when no tags file or tag is found.
    /// </summary>
    public async Task<bool> GoToTagAsync()
    {
        if (Current is not { File: { } file } doc)
            return false;
        var caret = doc.CaretIndex;
        var end = caret;
        while (end < doc.Text.Length && EditorText.IsWordChar(doc.Text[end]))
            end++;
        var word = EditorText.WordBefore(doc.Text, end);
        if (word.Length == 0)
            return false;
        for (var dir = file.Parent; ; dir = dir.Parent!)
        {
            var tagsPath = Path.Combine(dir.DisplayPath, "tags");
            if (System.IO.File.Exists(tagsPath))
            {
                var tags = EditorText.FindTag(System.IO.File.ReadLines(tagsPath), word);
                if (tags.Count == 0)
                {
                    StatusText = Loc.F("No such tag: {0}", word);
                    return false;
                }
                var tag = tags[0];
                var path = Path.IsPathRooted(tag.File) ? tag.File : Path.GetFullPath(Path.Combine(dir.DisplayPath, tag.File));
                var location = Location.LocalFromPath(path);
                var target = await OpenAsync(new FileRef(location.Parent!, location.Name!.Value));
                if (EditorText.ResolveTag(tag, target.Text) is { } line)
                    GoToLine(line);
                return true;
            }
            if (dir.Parent is null)
                break;
        }
        StatusText = Loc.T("No “tags” file in this directory or above (ctags -R).");
        return false;
    }
}
