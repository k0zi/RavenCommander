using RavenCommander.Core.Localization;
using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RavenCommander.Core;
using RavenCommander.Core.Locations;
using RavenCommander.Core.Providers;
using RavenCommander.Core.Search;
using RavenCommander.Desktop.Services;

namespace RavenCommander.Desktop.ViewModels;

/// <summary>One row of the result list (a duplicate group shares its <see cref="Group"/>).</summary>
public sealed record SearchResultRow(SearchHit Hit, int? Group = null)
{
    public string Path => Hit.File.DisplayPath;
    public string Detail => Hit switch
    {
        { LineNumber: { } line } => string.Create(CultureInfo.CurrentCulture, $"{line}: {Hit.LineText}"),
        { ByteOffset: { } offset } => string.Create(CultureInfo.InvariantCulture, $"0x{offset:X}"),
        _ => Hit.Entry.IsDirectoryLike ? "<DIR>" : Hit.Entry.Size.ToString("N0", CultureInfo.CurrentCulture),
    };
    public string GroupText => Group is { } g ? string.Create(CultureInfo.CurrentCulture, $"#{g}") : string.Empty;
}

/// <summary>
/// S01–S03: the search window. Results stream in while searching; they can be sent to a panel (P10),
/// refined (search in results), saved as a template, and the window remembers its history.
/// </summary>
[Requirement("S01"), Requirement("S02"), Requirement("S03")]
public sealed partial class SearchViewModel : ObservableObject
{
    private readonly ProviderRegistry _providers;
    private readonly SettingsStore _settings;
    private readonly Action<Action> _post;
    private CancellationTokenSource? _cts;

    public SearchViewModel(ProviderRegistry providers, SettingsStore settings, Action<Action> post, Location start, IReadOnlyList<FileRef>? within = null)
    {
        _providers = providers;
        _settings = settings;
        _post = post;
        StartPath = start.Provider == ProviderId.Local ? start.DisplayPath : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        Within = within;
        SearchInResults = within != null;
    }

    /// <summary>The files of the result panel the window was opened on (search in results).</summary>
    public IReadOnlyList<FileRef>? Within { get; }
    public bool CanSearchInResults => Within != null;

    [ObservableProperty] public partial string StartPath { get; set; }
    [ObservableProperty] public partial string NamePattern { get; set; } = "*";
    [ObservableProperty] public partial bool NameIsRegex { get; set; }
    [ObservableProperty] public partial string ExcludeDirectories { get; set; } = string.Empty;
    [ObservableProperty] public partial string MaxDepth { get; set; } = string.Empty;
    [ObservableProperty] public partial bool IncludeHidden { get; set; } = true;
    [ObservableProperty] public partial bool FollowLinks { get; set; }
    /// <summary>0 files and directories, 1 files, 2 directories.</summary>
    [ObservableProperty] public partial int KindIndex { get; set; }
    [ObservableProperty] public partial string MinSize { get; set; } = string.Empty;
    [ObservableProperty] public partial string MaxSize { get; set; } = string.Empty;
    [ObservableProperty] public partial string ModifiedAfter { get; set; } = string.Empty;
    [ObservableProperty] public partial string ModifiedBefore { get; set; } = string.Empty;
    [ObservableProperty] public partial string ContentText { get; set; } = string.Empty;
    /// <summary>Index into <see cref="ContentMode"/>.</summary>
    [ObservableProperty] public partial int ContentModeIndex { get; set; }
    [ObservableProperty] public partial bool ContentCaseSensitive { get; set; }
    [ObservableProperty] public partial bool ContentInvert { get; set; }
    [ObservableProperty] public partial string ContentEncoding { get; set; } = "utf-8";
    [ObservableProperty] public partial bool SearchInResults { get; set; }
    [ObservableProperty] public partial bool FindDuplicates { get; set; }
    [ObservableProperty] public partial bool DuplicatesSameName { get; set; }
    [ObservableProperty] public partial bool DuplicatesVerifyBytes { get; set; }

    [ObservableProperty] public partial bool IsRunning { get; private set; }
    [ObservableProperty] public partial string StatusText { get; private set; } = string.Empty;
    [ObservableProperty] public partial SearchResultRow? SelectedResult { get; set; }

    public ObservableCollection<SearchResultRow> Results { get; } = [];
    public IReadOnlyList<string> Encodings => Core.Text.TextEncodings.Common;
    public IReadOnlyList<string> NameHistory => _settings.App.SearchHistory;
    public IReadOnlyList<string> ContentHistory => _settings.App.ContentHistory;
    public IReadOnlyList<string> TemplateNames => [.. _settings.App.SearchTemplates.Select(t => t.Name)];

    /// <summary>The user wants the results in a panel (P10).</summary>
    public event Action<SearchViewModel>? FeedToPanelRequested;
    /// <summary>The user wants the panel to go to a result.</summary>
    public event Action<SearchHit>? GoToRequested;
    /// <summary>Raised when a search ended (normally, cancelled or with an error).</summary>
    public event Action? Finished;

    /// <summary>The query of the fields, or an error text.</summary>
    public (SearchQuery? Query, string? Error) BuildQuery()
    {
        var c = CultureInfo.CurrentCulture;
        static bool Size(string text, out long? value)
        {
            value = null;
            text = text.Trim();
            if (text.Length == 0)
                return true;
            var unit = 1L;
            var last = char.ToUpperInvariant(text[^1]);
            if (last is 'K' or 'M' or 'G')
            {
                unit = last == 'K' ? 1L << 10 : last == 'M' ? 1L << 20 : 1L << 30;
                text = text[..^1];
            }
            if (!double.TryParse(text.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var number) || number < 0)
                return false;
            value = (long)(number * unit);
            return true;
        }
        bool Date(string text, out DateTimeOffset? value)
        {
            value = null;
            if (text.Trim().Length == 0)
                return true;
            if (DateTime.TryParse(text.Trim(), c, DateTimeStyles.AssumeLocal, out var d)
                || DateTime.TryParse(text.Trim(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out d))
            {
                value = new DateTimeOffset(d);
                return true;
            }
            return false;
        }
        if (!Size(MinSize, out var min) || !Size(MaxSize, out var max))
            return (null, Loc.T("Invalid size (e.g. 10, 4K, 1.5M, 2G)."));
        if (!Date(ModifiedAfter, out var after) || !Date(ModifiedBefore, out var before))
            return (null, Loc.T("Invalid date (e.g. 2024-05-01)."));
        int? depth = null;
        if (MaxDepth.Trim().Length > 0)
        {
            if (!int.TryParse(MaxDepth.Trim(), NumberStyles.None, c, out var d))
                return (null, Loc.T("Depth must be a non-negative integer."));
            depth = d;
        }
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var roots = StartPath.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(p => Location.LocalFromPath(Path.GetFullPath(StartupOptions.ExpandHome(p, home)))).ToList();
        var query = new SearchQuery
        {
            Roots = roots,
            Files = SearchInResults ? Within : null,
            NamePattern = NamePattern,
            NameIsRegex = NameIsRegex,
            ExcludeDirectories = ExcludeDirectories,
            MaxDepth = depth,
            IncludeHidden = IncludeHidden,
            FollowLinks = FollowLinks,
            Kinds = (SearchKinds)KindIndex,
            MinSize = min,
            MaxSize = max,
            ModifiedAfter = after,
            ModifiedBefore = before,
            Content = ContentText.Length == 0 ? null : new ContentQuery(ContentText, (ContentMode)ContentModeIndex)
            {
                CaseSensitive = ContentCaseSensitive,
                Invert = ContentInvert,
                Encoding = ContentEncoding,
            },
        };
        return query.Validate() is { } error ? (null, error) : (query, null);
    }

    [RelayCommand]
    public async Task StartAsync()
    {
        Stop();
        var (query, error) = BuildQuery();
        if (query is null)
        {
            StatusText = error!;
            return;
        }
        Remember();
        Results.Clear();
        IsRunning = true;
        var cts = new CancellationTokenSource();
        _cts = cts;
        var ct = cts.Token;
        var findDuplicates = FindDuplicates;
        var options = new DuplicateOptions { SameName = DuplicatesSameName, VerifyBytes = DuplicatesVerifyBytes };
        var started = System.Diagnostics.Stopwatch.StartNew();
        string current = string.Empty;
        var errors = 0;
        try
        {
            await Task.Run(async () =>
            {
                if (findDuplicates)
                {
                    var groups = await new DuplicateFinder(_providers).FindAsync(query, options, ct,
                        new Progress<string>(p => current = p)).ConfigureAwait(false);
                    var rows = groups.SelectMany((g, i) => g.Files.Select(f => new SearchResultRow(f, i + 1))).ToList();
                    _post(() =>
                    {
                        foreach (var r in rows)
                            Results.Add(r);
                    });
                    return;
                }
                var batch = new List<SearchResultRow>();
                var lastFlush = started.ElapsedMilliseconds;
                void Flush()
                {
                    var rows = batch.ToList();
                    batch.Clear();
                    var where = current;
                    _post(() =>
                    {
                        foreach (var r in rows)
                            Results.Add(r);
                        StatusText = string.Format(CultureInfo.CurrentCulture, Loc.T("{0:N0} matches · {1}"), Results.Count, where);
                    });
                }
                await foreach (var hit in new FileSearch(_providers).RunAsync(query, ct, d => current = d.DisplayPath, _ => Interlocked.Increment(ref errors)).ConfigureAwait(false))
                {
                    batch.Add(new SearchResultRow(hit));
                    if (started.ElapsedMilliseconds - lastFlush > 100)
                    {
                        lastFlush = started.ElapsedMilliseconds;
                        Flush();
                    }
                }
                Flush();
            }, ct);
            StatusText = string.Format(CultureInfo.CurrentCulture, findDuplicates ? Loc.T("{0:N0} files in duplicate groups · {1:0.0} s") : Loc.T("{0:N0} matches · {1:0.0} s"),
                Results.Count, started.Elapsed.TotalSeconds)
                + (errors > 0 ? string.Format(CultureInfo.CurrentCulture, Loc.T(" · {0:N0} unreadable locations"), errors) : string.Empty);
        }
        catch (OperationCanceledException)
        {
            StatusText = string.Format(CultureInfo.CurrentCulture, Loc.T("Cancelled · {0:N0} matches"), Results.Count);
        }
        catch (Exception ex) when (ex is ArgumentException or FileSystemException or IOException)
        {
            StatusText = ex.Message;
        }
        finally
        {
            if (_cts == cts)
                _cts = null;
            IsRunning = false;
            Finished?.Invoke();
        }
    }

    [RelayCommand]
    public void Stop() => Interlocked.Exchange(ref _cts, null)?.Cancel();

    [RelayCommand]
    private void FeedToPanel()
    {
        if (Results.Count > 0)
            FeedToPanelRequested?.Invoke(this);
    }

    [RelayCommand]
    private void GoTo()
    {
        if ((SelectedResult ?? Results.FirstOrDefault()) is { } row)
            GoToRequested?.Invoke(row.Hit);
    }

    /// <summary>A title for the result panel.</summary>
    public string ResultTitle => ContentText.Length > 0 ? $"{NamePattern} ⊃ {ContentText}" : NamePattern;

    private void Remember()
    {
        var app = _settings.App;
        try
        {
            _settings.SaveApp(app with
            {
                SearchHistory = SettingsStore.Remember(app.SearchHistory, NamePattern),
                ContentHistory = SettingsStore.Remember(app.ContentHistory, ContentText),
            });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // history is a convenience
        }
        OnPropertyChanged(nameof(NameHistory));
        OnPropertyChanged(nameof(ContentHistory));
    }

    // ---- templates ----

    private Dictionary<string, string> Fields() => new()
    {
        [nameof(StartPath)] = StartPath,
        [nameof(NamePattern)] = NamePattern,
        [nameof(NameIsRegex)] = NameIsRegex.ToString(),
        [nameof(ExcludeDirectories)] = ExcludeDirectories,
        [nameof(MaxDepth)] = MaxDepth,
        [nameof(IncludeHidden)] = IncludeHidden.ToString(),
        [nameof(FollowLinks)] = FollowLinks.ToString(),
        [nameof(KindIndex)] = KindIndex.ToString(CultureInfo.InvariantCulture),
        [nameof(MinSize)] = MinSize,
        [nameof(MaxSize)] = MaxSize,
        [nameof(ModifiedAfter)] = ModifiedAfter,
        [nameof(ModifiedBefore)] = ModifiedBefore,
        [nameof(ContentText)] = ContentText,
        [nameof(ContentModeIndex)] = ContentModeIndex.ToString(CultureInfo.InvariantCulture),
        [nameof(ContentCaseSensitive)] = ContentCaseSensitive.ToString(),
        [nameof(ContentInvert)] = ContentInvert.ToString(),
        [nameof(ContentEncoding)] = ContentEncoding,
    };

    public void SaveTemplate(string name)
    {
        var app = _settings.App;
        _settings.SaveApp(app with { SearchTemplates = [.. app.SearchTemplates.Where(t => t.Name != name), new SearchTemplate(name, Fields())] });
        OnPropertyChanged(nameof(TemplateNames));
    }

    public void LoadTemplate(string name)
    {
        if (_settings.App.SearchTemplates.FirstOrDefault(t => t.Name == name) is not { } t)
            return;
        string S(string key, string current) => t.Fields.GetValueOrDefault(key) ?? current;
        bool B(string key, bool current) => bool.TryParse(t.Fields.GetValueOrDefault(key), out var v) ? v : current;
        int I(string key, int current) => int.TryParse(t.Fields.GetValueOrDefault(key), NumberStyles.None, CultureInfo.InvariantCulture, out var v) ? v : current;
        StartPath = S(nameof(StartPath), StartPath);
        NamePattern = S(nameof(NamePattern), NamePattern);
        NameIsRegex = B(nameof(NameIsRegex), NameIsRegex);
        ExcludeDirectories = S(nameof(ExcludeDirectories), ExcludeDirectories);
        MaxDepth = S(nameof(MaxDepth), MaxDepth);
        IncludeHidden = B(nameof(IncludeHidden), IncludeHidden);
        FollowLinks = B(nameof(FollowLinks), FollowLinks);
        KindIndex = I(nameof(KindIndex), KindIndex);
        MinSize = S(nameof(MinSize), MinSize);
        MaxSize = S(nameof(MaxSize), MaxSize);
        ModifiedAfter = S(nameof(ModifiedAfter), ModifiedAfter);
        ModifiedBefore = S(nameof(ModifiedBefore), ModifiedBefore);
        ContentText = S(nameof(ContentText), ContentText);
        ContentModeIndex = I(nameof(ContentModeIndex), ContentModeIndex);
        ContentCaseSensitive = B(nameof(ContentCaseSensitive), ContentCaseSensitive);
        ContentInvert = B(nameof(ContentInvert), ContentInvert);
        ContentEncoding = S(nameof(ContentEncoding), ContentEncoding);
    }
}
