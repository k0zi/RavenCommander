using RavenCommander.Core.Localization;
using RavenCommander.Core;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RavenCommander.Core.Locations;
using RavenCommander.Core.Panels;
using RavenCommander.Core.Providers;

namespace RavenCommander.Desktop.ViewModels;

public sealed record BreadcrumbSegment(string Text, Location Location)
{
    public override string ToString() => Text;
}

/// <summary>View model of one file panel; the state lives in <see cref="PanelModel"/>.</summary>
public sealed partial class PanelViewModel : ObservableObject, IDisposable
{
    public PanelViewModel(string side, ProviderRegistry providers, Action<Action> post, Location initial)
    {
        Side = side;
        Model = new PanelModel(providers, post, initial);
        Model.ListingChanged += OnListingChanged;
        Model.CursorChanged += OnCursorChanged;
        Columns.Changed += () =>
        {
            OnPropertyChanged(nameof(ShowExtension));
            OnPropertyChanged(nameof(ShowSize));
            OnPropertyChanged(nameof(ShowDate));
            OnPropertyChanged(nameof(ShowMode));
            OnPropertyChanged(nameof(ShowOwner));
        };
    }

    private IReadOnlyList<PanelItem>? _rowsSource;

    public string Side { get; }
    public PanelModel Model { get; }

    /// <summary>P06: name colors; null draws every name in the theme color.</summary>
    public ColorRuleSet? ColorRules { get; init; }

    /// <summary>Owner and group names of a uid and gid, for the owner column.</summary>
    public Func<uint, uint, string>? OwnerNames { get; init; }

    // ---- view mode and columns (P04) ----

    /// <summary>Brief view: names only, in several columns (TC Ctrl+F1); otherwise the detailed list.</summary>
    [ObservableProperty]
    public partial bool IsBrief { get; set; }

    /// <summary>P04 (TC Ctrl+Shift+F1): tiles with pictures of image files, several per row.</summary>
    [ObservableProperty]
    public partial bool IsThumbnails { get; set; }

    /// <summary>Tiles in one row of the thumbnail view (set by the view): Up/Down step by it.</summary>
    public int TilesPerRow { get; set; } = 1;

    partial void OnIsBriefChanged(bool value)
    {
        if (value)
            IsThumbnails = false;
        OnPropertyChanged(nameof(IsDetailed));
    }

    partial void OnIsThumbnailsChanged(bool value)
    {
        if (value)
            IsBrief = false;
        OnPropertyChanged(nameof(IsDetailed));
    }

    /// <summary>U06: the accessible name of the file list ("File list: /home/x").</summary>
    public string AccessibleListName => Loc.T("File list: ") + Model.Location.DisplayPath;

    /// <summary>The detailed list with column headers (neither brief nor thumbnails).</summary>
    public bool IsDetailed => !IsBrief && !IsThumbnails;

    /// <summary>P05: order, widths and visibility of the detailed view's columns.</summary>
    public ColumnLayout Columns { get; } = new();

    public bool ShowExtension { get => Columns[PanelColumn.Extension].Visible; set => Columns.SetVisible(PanelColumn.Extension, value); }
    public bool ShowSize { get => Columns[PanelColumn.Size].Visible; set => Columns.SetVisible(PanelColumn.Size, value); }
    public bool ShowDate { get => Columns[PanelColumn.Date].Visible; set => Columns.SetVisible(PanelColumn.Date, value); }
    /// <summary>Permissions as "rwxr-xr-x".</summary>
    public bool ShowMode { get => Columns[PanelColumn.Mode].Visible; set => Columns.SetVisible(PanelColumn.Mode, value); }
    public bool ShowOwner { get => Columns[PanelColumn.Owner].Visible; set => Columns.SetVisible(PanelColumn.Owner, value); }

    /// <summary>A new tab takes over the view of the tab it was opened from.</summary>
    public void CopyViewFrom(PanelViewModel other)
    {
        IsBrief = other.IsBrief;
        IsThumbnails = other.IsThumbnails;
        Columns.CopyFrom(other.Columns);
    }

    [ObservableProperty]
    public partial IReadOnlyList<PanelRowViewModel> Rows { get; private set; } = [];

    [ObservableProperty]
    public partial IReadOnlyList<BreadcrumbSegment> Breadcrumb { get; private set; } = [];

    [ObservableProperty]
    public partial bool IsActive { get; set; }

    [ObservableProperty]
    public partial bool IsEditingPath { get; set; }

    [ObservableProperty]
    public partial string PathText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string StatusText { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string? ErrorText { get; private set; }

    /// <summary>P03: user-given tab title; null shows the directory name.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TabTitle))]
    public partial string? CustomTitle { get; set; }

    /// <summary>Tab caption; a locked tab is marked with '*' (Total Commander style).</summary>
    public string TabTitle =>
        (Model.Lock == TabLock.None ? string.Empty : "*") + (CustomTitle ?? Model.Location.Name?.Display ?? Model.Location.DisplayPath);

    [ObservableProperty]
    public partial bool IsCurrentTab { get; set; }

    /// <summary>P06: text typed into the panel; jumps to the first match or filters, by <see cref="QuickFilterMode"/>.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(QuickSearchCaption))]
    public partial string QuickSearch { get; private set; } = string.Empty;

    public bool QuickFilterMode { get; set; }

    public string QuickSearchCaption => QuickSearch.Length == 0 ? string.Empty : (QuickFilterMode ? Loc.T("Filter: ") : Loc.T("Search: ")) + QuickSearch;

    public bool IsQuickSearching => QuickSearch.Length > 0;

    [Requirement("P06")]
    public void TypeQuickSearch(string text)
    {
        var next = QuickSearch + text;
        if (QuickFilterMode)
        {
            QuickSearch = next;
            Model.SetFilter(next);
        }
        else if (Model.JumpToPrefix(next))
        {
            QuickSearch = next; // keys that match nothing are ignored, as in TC
        }
        OnPropertyChanged(nameof(IsQuickSearching));
    }

    public void BackspaceQuickSearch()
    {
        if (QuickSearch.Length == 0)
            return;
        QuickSearch = QuickSearch[..^1];
        if (QuickFilterMode)
            Model.SetFilter(QuickSearch);
        OnPropertyChanged(nameof(IsQuickSearching));
    }

    /// <summary>Ends typing; in jump mode the cursor stays, a filter stays until <paramref name="clearFilter"/>.</summary>
    public void EndQuickSearch(bool clearFilter)
    {
        QuickSearch = string.Empty;
        if (clearFilter && Model.Filter != null)
            Model.SetFilter(null);
        OnPropertyChanged(nameof(IsQuickSearching));
    }

    /// <summary>F3 in quick search: next match.</summary>
    public void NextQuickMatch()
    {
        if (QuickSearch.Length > 0 && !QuickFilterMode)
            Model.JumpToPrefix(QuickSearch, next: true);
    }

    // column headers with the sort indicator (P05)
    public string NameHeader => Header(Loc.T("Name"), PanelSortKey.Name);
    public string ExtensionHeader => Header(Loc.T("Ext."), PanelSortKey.Extension);
    public string SizeHeader => Header(Loc.T("Size"), PanelSortKey.Size);
    public string DateHeader => Header(Loc.T("Date"), PanelSortKey.Modified);

    private string Header(string text, PanelSortKey key) =>
        Model.Sort.Key == key ? text + (Model.Sort.Descending ? " ▼" : " ▲") : text;

    [RelayCommand]
    private void SortBy(PanelSortKey key) => Model.SortBy(key);

    /// <summary>Rows that fit in the view; set by the view, used by PageUp/PageDown.</summary>
    public int PageSize { get; set; } = 20;

    /// <summary>The cursor. Bound two-way to the list's selected index (the list selection is the cursor, not the marking).</summary>
    public int CursorIndex
    {
        get => Model.CursorIndex;
        set
        {
            if (value >= 0)
                Model.SetCursor(value);
        }
    }

    public Location Location => Model.Location;

    public Task NavigateAsync(Location location, FileName? focus = null) => Model.NavigateAsync(location, focus);

    [RelayCommand]
    private Task NavigateToSegmentAsync(BreadcrumbSegment? segment) =>
        segment is null || segment.Location == Model.Location ? Task.CompletedTask : Model.NavigateAsync(segment.Location);

    public void BeginEditPath()
    {
        PathText = Model.Location.DisplayPath;
        IsEditingPath = true;
    }

    public void CancelEditPath() => IsEditingPath = false;

    /// <summary>Navigates to the typed path (absolute, or relative to the current location, "~" expanded).</summary>
    public async Task CommitPathAsync()
    {
        var text = PathText.Trim();
        IsEditingPath = false;
        if (text.Length == 0)
            return;
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        text = StartupOptions.ExpandHome(text, home);
        var full = text.StartsWith('/') ? text : Model.Location.DisplayPath.TrimEnd('/') + "/" + text;
        await Model.NavigateAsync(Location.LocalFromPath(full));
    }

    private void OnListingChanged()
    {
        if (!ReferenceEquals(_rowsSource, Model.Items))
        {
            _rowsSource = Model.Items;
            Rows = Model.Items.Select(i => new PanelRowViewModel(i)
            {
                IsMarked = Model.IsSelected(i),
                RuleColor = ColorRules?.ColorOf(i),
                OwnerNames = OwnerNames,
                Directory = Model.Location,
                DirectorySize = i.IsDirectoryLike && Model.DirectorySizes.TryGetValue(i.Name, out var size) ? size : null,
            }).ToList();
        }
        Breadcrumb = BuildBreadcrumb(Model.Location);
        OnPropertyChanged(nameof(AccessibleListName));
        OnPropertyChanged(nameof(TabTitle));
        OnPropertyChanged(nameof(NameHeader));
        OnPropertyChanged(nameof(ExtensionHeader));
        OnPropertyChanged(nameof(SizeHeader));
        OnPropertyChanged(nameof(DateHeader));
        ErrorText = Model.Error;
        UpdateStatus();
        OnPropertyChanged(nameof(CursorIndex));
        OnPropertyChanged(nameof(Location));
    }

    private void OnCursorChanged()
    {
        var sizes = Model.DirectorySizes;
        foreach (var row in Rows)
        {
            row.IsMarked = Model.IsSelected(row.Item);
            if (sizes.Count > 0 && row.Item.IsDirectoryLike && sizes.TryGetValue(row.Item.Name, out var size))
                row.DirectorySize = size;
        }
        OnPropertyChanged(nameof(CursorIndex));
        UpdateStatus();
    }

    private void UpdateStatus()
    {
        var c = CultureInfo.CurrentCulture;
        if (Model.IsLoading)
        {
            StatusText = string.Format(c, Loc.T("Loading… {0:N0} items"), Model.LoadingCount);
            return;
        }
        var items = Model.Items.Where(i => !i.IsParentLink).ToList();
        var dirs = items.Count(i => i.IsDirectoryLike);
        var files = items.Count - dirs;
        var marked = Model.Selection.Count;
        var text = Loc.P("{0:N0} file|{0:N0} files", files, files) + ", " + Loc.P("{0:N0} directory|{0:N0} directories", dirs, dirs);
        if (Model.Filter is { } filter)
            text += string.Format(c, Loc.T(" · filter: {0}"), filter);
        if (!Model.ViewFilter.IsAll)
            text += string.Format(c, Loc.T(" · view: {0}"), Model.ViewFilter);
        if (marked > 0)
            text += string.Format(c, Loc.T(" · marked: {0:N0} ({1})"), marked, FormatSize(Model.SelectedBytes));
        if (Model.Space is { } space)
            text += string.Format(c, Loc.T(" · free: {0} / {1}"), FormatSize(space.Available), FormatSize(space.Total));
        StatusText = text;
    }

    internal static string FormatSize(long bytes)
    {
        string[] units = ["B", "KiB", "MiB", "GiB", "TiB", "PiB"];
        double v = bytes;
        var u = 0;
        while (v >= 1024 && u < units.Length - 1)
        {
            v /= 1024;
            u++;
        }
        return u == 0 ? $"{bytes:N0} B" : string.Format(CultureInfo.CurrentCulture, "{0:0.#} {1}", v, units[u]);
    }

    private static List<BreadcrumbSegment> BuildBreadcrumb(Location location)
    {
        var list = new List<BreadcrumbSegment>();
        for (Location? l = location; l != null; l = l.Parent)
            list.Add(new BreadcrumbSegment(l.Name?.Display ?? l.Root, l));
        list.Reverse();
        return list;
    }

    public void Dispose() => Model.Dispose();
}
