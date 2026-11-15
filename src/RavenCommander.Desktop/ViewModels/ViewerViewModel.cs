using RavenCommander.Core.Localization;
using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using RavenCommander.Archives;
using RavenCommander.Core;
using RavenCommander.Core.Locations;
using RavenCommander.Core.Panels;
using RavenCommander.Core.Providers;
using RavenCommander.Core.Search;
using RavenCommander.Core.Text;
using RavenCommander.Core.Viewer;

namespace RavenCommander.Desktop.ViewModels;

public enum ViewerMode
{
    Text,
    Hex,
    Image,
    Markdown,
}

/// <summary>
/// V01/V02: the file viewer (F3). Text and hex views page through <see cref="WindowedFileReader"/>, so
/// any size opens instantly; images and Markdown are rendered; compressed text is unpacked and man
/// pages (or other configured types) are shown through a filter command.
/// </summary>
[Requirement("V01"), Requirement("V02")]
public sealed partial class ViewerViewModel : ObservableObject, IDisposable
{
    public const long MaxInMemory = 256L << 20;
    private static readonly string[] ImageExtensions = ["png", "jpg", "jpeg", "gif", "bmp", "webp", "ico"];
    private static readonly string[] MarkdownExtensions = ["md", "markdown"];
    private static readonly string[] HtmlExtensions = ["html", "htm", "xhtml"];

    private readonly ProviderRegistry _providers;
    private readonly IReadOnlyList<FileRef> _siblings;
    private readonly IReadOnlyDictionary<string, string> _filters;
    private WindowedFileReader? _reader;
    private int _index;

    public ViewerViewModel(ProviderRegistry providers, FileRef file, IReadOnlyList<FileRef>? siblings = null,
        IReadOnlyDictionary<string, string>? filters = null)
    {
        _providers = providers;
        _siblings = siblings is { Count: > 0 } ? siblings : [file];
        _index = Math.Max(0, _siblings.ToList().FindIndex(s => s == file));
        _filters = filters ?? new Dictionary<string, string>();
        File = file;
    }

    [ObservableProperty] public partial FileRef File { get; private set; }
    [ObservableProperty] public partial ViewerMode Mode { get; private set; }
    [ObservableProperty] public partial Encoding Encoding { get; private set; } = new UTF8Encoding(false);
    [ObservableProperty] public partial bool Wrap { get; set; } = true;
    [ObservableProperty] public partial bool Follow { get; set; }
    /// <summary>Byte offset of the first shown line or hex row.</summary>
    [ObservableProperty] public partial long Top { get; private set; }
    [ObservableProperty] public partial IReadOnlyList<string> Lines { get; private set; } = [];
    [ObservableProperty] public partial string? MarkdownText { get; private set; }
    [ObservableProperty] public partial byte[]? ImageData { get; private set; }
    [ObservableProperty] public partial string StatusText { get; private set; } = string.Empty;
    [ObservableProperty] public partial string? Error { get; private set; }
    /// <summary>Byte offset of the last search hit (highlighted in the status).</summary>
    [ObservableProperty] public partial long? Found { get; private set; }

    /// <summary>A viewer plugin (WLX) for local files the viewer cannot show itself: its text, or null.</summary>
    public Func<string, Task<string?>>? PluginRenderer { get; init; }

    /// <summary>A filter command produced the text (e.g. a formatted man page).</summary>
    public string? FilterCommand { get; private set; }
    public long Length => _reader?.Length ?? 0;
    public int PageLines { get; set; } = 30;
    public string Title => File.Name.Display + (FilterCommand != null ? Loc.T(" (filtered)") : string.Empty);
    public List<long> Bookmarks { get; } = [];
    private bool CanPage => _reader != null && Mode is ViewerMode.Text or ViewerMode.Hex;

    public async Task OpenAsync(CancellationToken cancellationToken = default)
    {
        CloseReader();
        Error = null;
        MarkdownText = null;
        ImageData = null;
        FilterCommand = null;
        Top = 0;
        Found = null;
        var ext = File.Name.Extension.ToLowerInvariant();
        try
        {
            if (ImageExtensions.Contains(ext))
            {
                ImageData = await ReadAllAsync(cancellationToken);
                Mode = ViewerMode.Image;
            }
            else if (MarkdownExtensions.Contains(ext) && !ShowSource)
            {
                var (text, _) = TextDocument.Decode(await ReadAllAsync(cancellationToken));
                MarkdownText = text;
                Mode = ViewerMode.Markdown;
            }
            else if (HtmlExtensions.Contains(ext) && !ShowSource)
            {
                // rendered through Markdown; T shows the source
                var (text, _) = TextDocument.Decode(await ReadAllAsync(cancellationToken));
                MarkdownText = HtmlToMarkdown.Convert(text);
                Mode = ViewerMode.Markdown;
            }
            else
            {
                await OpenTextAsync(ext, cancellationToken);
            }
        }
        catch (Exception ex) when (ex is FileSystemException or IOException or InvalidDataException or UnauthorizedAccessException)
        {
            Error = ex.Message;
            Lines = [];
        }
        OnPropertyChanged(nameof(Title));
        Refresh();
    }

    private async Task OpenTextAsync(string ext, CancellationToken ct)
    {
        Stream stream;
        if (PluginRenderer != null && File.Parent.Provider == ProviderId.Local
            && await PluginRenderer(File.DisplayPath) is { } rendered)
        {
            stream = new MemoryStream(Encoding.UTF8.GetBytes(rendered));
            FilterCommand = Loc.T("plugin");
        }
        else if (FilterFor(File.Name.Display) is { } command && File.Parent.Provider == ProviderId.Local)
        {
            stream = new MemoryStream(await RunFilterAsync(command, File.DisplayPath, ct));
            FilterCommand = command;
        }
        else if (ArchiveFormats.Detect(File.Name.Display) is { } format && ArchiveFormats.IsSingleFile(format))
        {
            // compressed text (gz, bz2, xz, zst): unpacked into memory (bounded)
            var raw = await _providers.Get(File.Parent).OpenReadAsync(File.Parent, File.Name, ct);
            await using var _ = raw;
            await using var unzip = ArchiveFormats.Decompress(raw, format);
            var memory = new MemoryStream();
            var buffer = new byte[1 << 16];
            int n;
            while ((n = await unzip.ReadAsync(buffer, ct)) > 0)
            {
                if (memory.Length + n > MaxInMemory)
                    throw new InvalidDataException(Loc.T("The unpacked content is too large for the viewer."));
                memory.Write(buffer, 0, n);
            }
            memory.Position = 0;
            stream = memory;
        }
        else
        {
            stream = await _providers.Get(File.Parent).OpenReadAsync(File.Parent, File.Name, ct);
            if (!stream.CanSeek)
            {
                var memory = new MemoryStream();
                await stream.CopyToAsync(memory, ct);
                await stream.DisposeAsync();
                memory.Position = 0;
                stream = memory;
            }
        }
        _reader = new WindowedFileReader(stream);
        var head = new byte[Math.Min(8192, _reader.Length)];
        _reader.Read(0, head);
        var binary = Array.IndexOf(head, (byte)0) >= 0 && !(head.Length >= 2 && (head[0], head[1]) is (0xFF, 0xFE) or (0xFE, 0xFF));
        var (encoding, bom) = TextEncodings.Detect(head);
        Encoding = encoding;
        Top = bom;
        Mode = binary ? ViewerMode.Hex : ViewerMode.Text;
    }

    private string? FilterFor(string name) =>
        _filters.FirstOrDefault(kv => new FileMask(kv.Key).IsMatch(name)).Value;

    /// <summary>Runs a filter command ("%f" is the file) without a shell; its output is the text shown.</summary>
    internal static async Task<byte[]> RunFilterAsync(string command, string path, CancellationToken ct)
    {
        var words = Linux.Platform.DesktopApps.SplitExec(command).Select(w => w == "%f" ? path : w).ToList();
        if (!words.Contains(path))
            words.Add(path);
        var psi = new ProcessStartInfo(words[0]) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (var w in words.Skip(1))
            psi.ArgumentList.Add(w);
        psi.Environment["MANWIDTH"] = "100";
        using var process = Process.Start(psi) ?? throw new IOException(Loc.F("Cannot start: {0}", command));
        using var memory = new MemoryStream();
        var copy = process.StandardOutput.BaseStream.CopyToAsync(memory, ct);
        var errors = process.StandardError.ReadToEndAsync(ct);
        await process.WaitForExitAsync(ct);
        await copy;
        if (process.ExitCode != 0 && memory.Length == 0)
            throw new IOException($"{command}: {(await errors).Trim()}");
        return memory.ToArray();
    }

    private async Task<byte[]> ReadAllAsync(CancellationToken ct)
    {
        var stream = await _providers.Get(File.Parent).OpenReadAsync(File.Parent, File.Name, ct);
        await using var _ = stream;
        using var memory = new MemoryStream();
        var buffer = new byte[1 << 16];
        int n;
        while ((n = await stream.ReadAsync(buffer, ct)) > 0)
        {
            if (memory.Length + n > MaxInMemory)
                throw new InvalidDataException(Loc.T("The file is too large for this view."));
            memory.Write(buffer, 0, n);
        }
        return memory.ToArray();
    }

    // ---- paging ----

    /// <summary>Re-reads the shown page (after moving, resizing or switching mode/encoding).</summary>
    public void Refresh()
    {
        var c = CultureInfo.CurrentCulture;
        if (_reader is null || !CanPage)
        {
            StatusText = Mode switch
            {
                ViewerMode.Image => Loc.T("Image"),
                ViewerMode.Markdown => "Markdown",
                _ => Error ?? string.Empty,
            };
            return;
        }
        if (Mode == ViewerMode.Hex)
        {
            Lines = [.. _reader.ReadHex(Top, PageLines).Select(FormatHex)];
        }
        else
        {
            Lines = [.. _reader.ReadLines(Top, PageLines, Encoding).Select(l => l.Text)];
        }
        var percent = _reader.Length == 0 ? 100 : (int)(100 * Math.Min(_reader.Length, Top + 1) / (double)_reader.Length);
        StatusText = string.Format(c, Loc.T("{0} · {1} · {2:N0} / {3:N0} bytes ({4}%){5}{6}"),
            Mode == ViewerMode.Hex ? Loc.T("Hex") : Loc.T("Text"), Encoding.WebName, Top, _reader.Length, percent,
            Found is { } f ? string.Format(c, Loc.T(" · match at: {0:N0}"), f) : string.Empty,
            Follow ? Loc.T(" · follow") : string.Empty);
    }

    internal static string FormatHex(HexRow row)
    {
        var sb = new StringBuilder(80);
        sb.Append(row.Offset.ToString("X10", CultureInfo.InvariantCulture)).Append("  ");
        for (var i = 0; i < 16; i++)
        {
            sb.Append(i < row.Bytes.Length ? row.Bytes[i].ToString("X2", CultureInfo.InvariantCulture) : "  ");
            sb.Append(i == 7 ? "  " : " ");
        }
        sb.Append(' ');
        foreach (var b in row.Bytes)
            sb.Append(b is >= 0x20 and < 0x7F ? (char)b : '.');
        return sb.ToString();
    }

    public void LineDown(int count = 1)
    {
        if (!CanPage)
            return;
        if (Mode == ViewerMode.Hex)
        {
            Top = Math.Clamp(Top + 16L * count, 0, LastTop());
        }
        else
        {
            var lines = _reader!.ReadLines(Top, count + 1, Encoding);
            if (lines.Count > count)
                Top = lines[count].Offset;
        }
        Refresh();
    }

    public void LineUp(int count = 1)
    {
        if (!CanPage)
            return;
        for (var i = 0; i < count && Top > 0; i++)
            Top = Mode == ViewerMode.Hex ? Math.Max(0, Top - 16) : _reader!.PreviousLineStart(Top, Encoding);
        Refresh();
    }

    public void PageDown() => LineDown(Math.Max(1, PageLines - 1));
    public void PageUp() => LineUp(Math.Max(1, PageLines - 1));

    public void Home()
    {
        Top = 0;
        Refresh();
    }

    public void End()
    {
        if (!CanPage)
            return;
        Top = LastTop();
        if (Mode == ViewerMode.Text)
        {
            for (var i = 1; i < PageLines && Top > 0; i++)
                Top = _reader!.PreviousLineStart(Top, Encoding);
        }
        Refresh();
    }

    private long LastTop() => Mode == ViewerMode.Hex
        ? Math.Max(0, (_reader!.Length + 15) / 16 * 16 - 16L * PageLines)
        : _reader!.LineStart(Math.Max(0, _reader.Length - 1), Encoding);

    /// <summary>Scroll bar position (0–1).</summary>
    public void ScrollTo(double fraction)
    {
        if (!CanPage)
            return;
        var offset = (long)(Math.Clamp(fraction, 0, 1) * _reader!.Length);
        Top = Mode == ViewerMode.Hex ? offset - offset % 16 : _reader.LineStart(offset, Encoding);
        Refresh();
    }

    /// <summary>"123" line, "0x1F00" or "$1F00" byte offset, "50%" position.</summary>
    public bool GoTo(string text)
    {
        if (!CanPage)
            return false;
        text = text.Trim();
        long? offset = null;
        if (text.EndsWith('%') && double.TryParse(text[..^1], NumberStyles.Float, CultureInfo.InvariantCulture, out var p))
            offset = (long)(_reader!.Length * Math.Clamp(p, 0, 100) / 100);
        else if ((text.StartsWith("0x", StringComparison.OrdinalIgnoreCase) || text.StartsWith('$'))
                 && long.TryParse(text.TrimStart('$')[(text.StartsWith('$') ? 0 : 2)..], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var hex))
            offset = hex;
        else if (int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var line))
            offset = Mode == ViewerMode.Hex ? (line - 1) * 16L : _reader!.OffsetOfLine(line, Encoding);
        if (offset is not { } o)
            return false;
        o = Math.Clamp(o, 0, Math.Max(0, _reader!.Length - 1));
        Top = Mode == ViewerMode.Hex ? o - o % 16 : _reader.LineStart(o, Encoding);
        Refresh();
        return true;
    }

    // ---- modes ----

    /// <summary>Markdown and HTML as source text instead of rendered.</summary>
    public bool ShowSource { get; private set; }

    /// <summary>T: switches Markdown and HTML between rendered and source view.</summary>
    public async Task ToggleSourceAsync()
    {
        var ext = File.Name.Extension.ToLowerInvariant();
        if (!MarkdownExtensions.Contains(ext) && !HtmlExtensions.Contains(ext))
            return;
        ShowSource = !ShowSource;
        await OpenAsync();
    }

    public void ToggleHex()
    {
        if (_reader is null)
            return;
        Mode = Mode == ViewerMode.Hex ? ViewerMode.Text : ViewerMode.Hex;
        Top = Mode == ViewerMode.Hex ? Top - Top % 16 : _reader.LineStart(Top, Encoding);
        Refresh();
    }

    public void SetEncoding(string name)
    {
        Encoding = TextEncodings.Get(name);
        if (_reader != null)
            Top = _reader.LineStart(_reader.AlignChar(Top, Encoding), Encoding);
        Refresh();
    }

    // ---- search ----

    public string LastSearch { get; private set; } = string.Empty;
    public bool LastSearchHex { get; private set; }
    public bool LastSearchCaseSensitive { get; private set; }

    /// <summary>Finds the text (or hex bytes) after the current hit (or before it); moves the view there.</summary>
    public bool Find(string text, bool hex, bool caseSensitive, bool backward = false)
    {
        if (_reader is null || text.Length == 0)
            return false;
        LastSearch = text;
        LastSearchHex = hex;
        LastSearchCaseSensitive = caseSensitive;
        var from = Found is { } f ? (backward ? f : f + 1) : (backward ? Top : Top);
        long? hit;
        if (hex)
        {
            var pattern = ContentMatcher.ParseHex(text);
            hit = backward ? null : _reader.FindBytes(pattern, from);
        }
        else
        {
            hit = _reader.FindText(text, from, Encoding, caseSensitive, backward);
        }
        if (hit is not { } offset)
            return false;
        Found = offset;
        if (Mode is not (ViewerMode.Text or ViewerMode.Hex))
            Mode = ViewerMode.Text;
        Top = Mode == ViewerMode.Hex ? offset - offset % 16 : _reader.LineStart(offset, Encoding);
        Refresh();
        return true;
    }

    public bool FindNext(bool backward = false) =>
        LastSearch.Length > 0 && Find(LastSearch, LastSearchHex, LastSearchCaseSensitive, backward);

    // ---- bookmarks ----

    public void AddBookmark()
    {
        if (!Bookmarks.Contains(Top))
            Bookmarks.Add(Top);
        Bookmarks.Sort();
    }

    public void GoToOffset(long offset)
    {
        if (_reader is null)
            return;
        Top = Mode == ViewerMode.Hex ? offset - offset % 16 : _reader.LineStart(offset, Encoding);
        Refresh();
    }

    public IReadOnlyList<string> BookmarkTexts() =>
        [.. Bookmarks.Select(b => string.Format(CultureInfo.CurrentCulture, "{0:N0}: {1}", b,
            _reader?.ReadLines(b, 1, Encoding).FirstOrDefault().Text ?? string.Empty))];

    // ---- other files, follow ----

    public bool HasNext => _index < _siblings.Count - 1;
    public bool HasPrevious => _index > 0;

    public async Task<bool> NextFileAsync(int delta)
    {
        var next = _index + delta;
        if (next < 0 || next >= _siblings.Count)
            return false;
        _index = next;
        File = _siblings[next];
        Bookmarks.Clear();
        await OpenAsync();
        return true;
    }

    /// <summary>Tail following (the view timer calls this): a grown file moves the view to its end.</summary>
    public void Tick()
    {
        if (!Follow || _reader is null || FilterCommand != null)
            return;
        var before = _reader.Length;
        _reader.Refresh();
        if (_reader.Length != before)
            End();
    }

    private void CloseReader()
    {
        _reader?.Dispose();
        _reader = null;
    }

    public void Dispose() => CloseReader();
}
