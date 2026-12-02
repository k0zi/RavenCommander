using RavenCommander.Core.Locations;
using RavenCommander.Core.Providers;

namespace RavenCommander.Core.Panels;

/// <summary>
/// State of one file panel: location, listed items, cursor and selection. Listing runs off the
/// UI thread; results are applied through <c>post</c> (the UI dispatcher), and results of a
/// request that was superseded by a newer navigation are dropped (generation check).
/// The cursor and the selection are independent: the selection is a set of names.
/// </summary>
[Requirement("M0")]
public sealed class PanelModel : IDisposable
{
    private readonly ProviderRegistry _providers;
    private readonly Action<Action> _post;
    private readonly HashSet<FileName> _selection = [];
    private readonly Dictionary<FileName, long> _directorySizes = [];
    private readonly List<HistoryEntry> _back = [];
    private readonly List<HistoryEntry> _forward = [];
    private HashSet<FileName> _savedSelection = [];
    /// <summary>TC Shift+cursor marking: true marks, false unmarks the passed items; null until the first Shift move.</summary>
    private bool? _paintMark;
    private CancellationTokenSource? _loadCts;
    private IDirectoryWatch? _watch;
    private Timer? _watchDebounce;
    private long _generation;

    public PanelModel(ProviderRegistry providers, Action<Action> post, Location initial)
    {
        _providers = providers;
        _post = post;
        Location = initial;
    }

    public Location Location { get; private set; }

    /// <summary>P03: a locked tab does not leave its directory (or its subtree); navigation is handed to <see cref="NavigationBlocked"/>.</summary>
    public TabLock Lock { get; private set; }
    public Location? LockRoot { get; private set; }

    /// <summary>Raised instead of navigating when the lock forbids it; the host opens the target in a new tab.</summary>
    public event Action<Location, FileName?>? NavigationBlocked;

    /// <summary>P03: a new tab inherits the view settings (sort, hidden files) before its first listing.</summary>
    public void CopyViewSettings(PanelModel other)
    {
        Sort = other.Sort;
        ShowHidden = other.ShowHidden;
        ViewFilter = other.ViewFilter;
    }

    /// <summary>P06: the lasting view filter (mask, only files); kept across navigation.</summary>
    public ViewFilter ViewFilter { get; private set; } = ViewFilter.All;

    [Requirement("P06")]
    public void SetViewFilter(ViewFilter filter)
    {
        ViewFilter = filter;
        SetFilter(Filter);
    }

    [Requirement("P03")]
    public void SetLock(TabLock mode)
    {
        Lock = mode;
        LockRoot = mode == TabLock.None ? null : Location;
        ListingChanged?.Invoke();
    }

    private bool IsAllowedByLock(Location target) => Lock switch
    {
        TabLock.None => true,
        TabLock.AllowSubdirectories => LockRoot is { } root && target.IsSameOrDescendantOf(root),
        _ => target == Location,
    };

    private IReadOnlyList<PanelItem> _unfiltered = [];

    /// <summary>P06: quick filter text ("abc" contains, or a mask such as "*.txt"); null shows everything.</summary>
    public string? Filter { get; private set; }

    [Requirement("P06")]
    public void SetFilter(string? text)
    {
        Filter = string.IsNullOrEmpty(text) ? null : text;
        var current = CurrentItem;
        Items = ApplyFilter(_unfiltered);
        _selection.IntersectWith(Items.Select(i => i.Name));
        var index = current is null ? -1 : FindItemIndex(current.Name, current.IsParentLink);
        CursorIndex = index >= 0 ? index : Math.Min(Items.Count - 1, Items.Count > 1 ? 1 : 0);
        ListingChanged?.Invoke();
        CursorChanged?.Invoke();
    }

    private int FindItemIndex(FileName name, bool parentLink)
    {
        for (var i = 0; i < Items.Count; i++)
            if (Items[i].IsParentLink == parentLink && Items[i].Name == name)
                return i;
        return -1;
    }

    private IReadOnlyList<PanelItem> ApplyFilter(IReadOnlyList<PanelItem> items)
    {
        if (!ViewFilter.IsAll)
        {
            var view = ViewFilter;
            items = [.. items.Where(view.Matches)];
        }
        if (Filter is not { } f)
            return items;
        Func<PanelItem, bool> match;
        if (f.Contains('*', StringComparison.Ordinal) || f.Contains('?', StringComparison.Ordinal))
        {
            var mask = new FileMask(f);
            match = i => mask.IsMatch(i.Name);
        }
        else
        {
            match = i => i.Name.Display.Contains(f, StringComparison.CurrentCultureIgnoreCase);
        }
        return [.. items.Where(i => i.IsParentLink || match(i))];
    }

    /// <summary>P06 quick search: moves the cursor to the first item (from the cursor on, wrapping) whose name starts with the text.</summary>
    [Requirement("P06")]
    public bool JumpToPrefix(string prefix, bool next = false)
    {
        if (Items.Count == 0 || prefix.Length == 0)
            return false;
        var start = next ? CursorIndex + 1 : CursorIndex;
        for (var k = 0; k < Items.Count; k++)
        {
            var i = (start + k) % Items.Count;
            if (!Items[i].IsParentLink && Items[i].Name.Display.StartsWith(prefix, StringComparison.CurrentCultureIgnoreCase))
            {
                SetCursor(i);
                return true;
            }
        }
        return false;
    }
    public IReadOnlyList<PanelItem> Items { get; private set; } = [];
    public int CursorIndex { get; private set; }
    public PanelItem? CurrentItem => CursorIndex >= 0 && CursorIndex < Items.Count ? Items[CursorIndex] : null;
    public IReadOnlySet<FileName> Selection => _selection;
    public bool IsLoading { get; private set; }
    public int LoadingCount { get; private set; }
    public string? Error { get; private set; }
    public SpaceInfo? Space { get; private set; }
    public bool ShowHidden { get; private set; } = true;
    public SortSpec Sort { get; private set; } = SortSpec.Default;
    public const int MaxHistory = 100;

    /// <summary>Locations visited before the current one (most recent last).</summary>
    public IReadOnlyList<HistoryEntry> BackHistory => _back;
    public IReadOnlyList<HistoryEntry> ForwardHistory => _forward;
    public bool CanGoBack => _back.Count > 0;
    public bool CanGoForward => _forward.Count > 0;

    /// <summary>Directory sizes computed on request (P08), by name, for the current listing.</summary>
    public IReadOnlyDictionary<FileName, long> DirectorySizes => _directorySizes;
    public TimeSpan WatchDebounce { get; set; } = TimeSpan.FromMilliseconds(300);

    /// <summary>Incremented on every navigation; results of older generations are discarded.</summary>
    public long Generation => Interlocked.Read(ref _generation);

    /// <summary>Raised (through the dispatcher) when the listing, location or loading state changes.</summary>
    public event Action? ListingChanged;
    /// <summary>Raised when the cursor or selection changes.</summary>
    public event Action? CursorChanged;

    public long SelectedBytes =>
        Items.Where(i => !i.IsParentLink && _selection.Contains(i.Name))
            .Sum(i => i.IsDirectoryLike ? _directorySizes.GetValueOrDefault(i.Name) : i.Entry.Size);

    public Task NavigateAsync(Location target, FileName? focus = null) => LoadAsync(target, focus, keepSelection: false, HistoryMove.Record);

    public Task ReloadAsync() => LoadAsync(Location, CurrentItem is { IsParentLink: false } c ? c.Name : null, keepSelection: true, HistoryMove.None);

    /// <summary>Reloads and puts the cursor on <paramref name="focus"/> (e.g. a newly created item).</summary>
    public Task ReloadAsync(FileName focus) => LoadAsync(Location, focus, keepSelection: true, HistoryMove.None);

    /// <summary>P02: back in the directory history; the cursor returns to where it was.</summary>
    [Requirement("P02")]
    public Task GoBackAsync() =>
        _back.Count == 0 ? Task.CompletedTask : LoadAsync(_back[^1].Location, _back[^1].Focus, keepSelection: false, HistoryMove.Back);

    [Requirement("P02")]
    public Task GoForwardAsync() =>
        _forward.Count == 0 ? Task.CompletedTask : LoadAsync(_forward[^1].Location, _forward[^1].Focus, keepSelection: false, HistoryMove.Forward);

    /// <summary>P06: shows or hides dot files.</summary>
    [Requirement("P06")]
    public Task SetShowHiddenAsync(bool show)
    {
        if (show == ShowHidden)
            return Task.CompletedTask;
        ShowHidden = show;
        return ReloadAsync();
    }

    /// <summary>P05: re-sorts the current listing; the cursor stays on the same item.</summary>
    [Requirement("P05")]
    public void SetSort(SortSpec spec)
    {
        Sort = spec;
        var current = CurrentItem;
        var items = _unfiltered.ToList();
        new PanelSorter(spec).Sort(items);
        _unfiltered = items;
        Items = ApplyFilter(items);
        CursorIndex = current is null ? 0 : Math.Max(0, Items.ToList().IndexOf(current));
        ListingChanged?.Invoke();
        CursorChanged?.Invoke();
    }

    /// <summary>Sorts by <paramref name="key"/>; choosing the current key again reverses the direction (TC behavior).</summary>
    public void SortBy(PanelSortKey key) =>
        SetSort(Sort.Key == key ? Sort with { Descending = !Sort.Descending } : Sort with { Key = key, Descending = false, FieldName = null, FieldValues = null });

    /// <summary>P05: secondary key for ties of the main key; choosing it again reverses it, the main key turns it off.</summary>
    public void ThenSortBy(PanelSortKey? key)
    {
        if (key is null || key == Sort.Key)
            SetSort(Sort with { ThenBy = null, ThenDescending = false });
        else
            SetSort(Sort.ThenBy == key ? Sort with { ThenDescending = !Sort.ThenDescending } : Sort with { ThenBy = key, ThenDescending = false });
    }

    /// <summary>P05: sorts by a plugin field; <paramref name="values"/> holds the value per name.</summary>
    public void SortByField(string field, IReadOnlyDictionary<FileName, string> values) =>
        SetSort(Sort with { Key = PanelSortKey.Field, FieldName = field, FieldValues = values, Descending = Sort.Key == PanelSortKey.Field && Sort.FieldName == field && !Sort.Descending });

    public Task NavigateUpAsync()
    {
        // the root of an archive leads back to the archive file
        if (Location.IsRoot && _providers.Get(Location) is IContainerProvider container && container.OuterOf(Location) is { } outer)
            return NavigateAsync(outer.Parent, outer.Name);
        var parent = Location.Parent;
        return parent is null ? Task.CompletedTask : NavigateAsync(parent, Location.Name);
    }

    /// <summary>Enter on the cursor: enters a directory (or ".."); returns the item when it is a file to open.</summary>
    public async Task<PanelItem?> ActivateCurrentAsync()
    {
        var item = CurrentItem;
        if (item is null)
            return null;
        if (item.IsParentLink)
        {
            await NavigateUpAsync().ConfigureAwait(false);
            return null;
        }
        if (item.IsDirectoryLike)
        {
            await NavigateAsync(item.RefIn(Location).AsLocation()).ConfigureAwait(false);
            return null;
        }
        return item;
    }

    private enum HistoryMove
    {
        None,
        Record,
        Back,
        Forward,
    }

    private async Task LoadAsync(Location target, FileName? focus, bool keepSelection, HistoryMove history)
    {
        if (history != HistoryMove.None && target != Location && !IsAllowedByLock(target))
        {
            NavigationBlocked?.Invoke(target, focus);
            return;
        }
        var generation = Interlocked.Increment(ref _generation);
        var cts = new CancellationTokenSource();
        Interlocked.Exchange(ref _loadCts, cts)?.Cancel();
        var token = cts.Token;

        _post(() =>
        {
            if (generation != Generation) return;
            IsLoading = true;
            LoadingCount = 0;
            ListingChanged?.Invoke();
        });

        var provider = _providers.Get(target);
        var items = new List<PanelItem>();
        var showHidden = ShowHidden;
        if (Sort.Key == PanelSortKey.Field && target != Location)
            Sort = Sort with { Key = PanelSortKey.Name, Descending = false, FieldName = null, FieldValues = null }; // the values belonged to the old directory
        var sort = Sort;
        SpaceInfo? space = null;
        Exception? error = null;
        try
        {
            await Task.Run(async () =>
            {
                var lastReport = Environment.TickCount64;
                await foreach (var batch in provider.ListAsync(target, token).ConfigureAwait(false))
                {
                    foreach (var e in batch)
                        if (showHidden || !e.IsHidden)
                            items.Add(new PanelItem(e));
                    if (Environment.TickCount64 - lastReport > 100)
                    {
                        lastReport = Environment.TickCount64;
                        var count = items.Count;
                        _post(() =>
                        {
                            if (generation != Generation) return;
                            LoadingCount = count;
                            ListingChanged?.Invoke();
                        });
                    }
                }
                if (!target.IsRoot || provider is IContainerProvider container && container.OuterOf(target) != null)
                    items.Add(PanelItem.ParentLink);
                PanelSorter.Sort(items, sort);
                try
                {
                    space = await provider.GetSpaceAsync(target, token).ConfigureAwait(false);
                }
                catch (FileSystemException)
                {
                    space = null;
                }
            }, token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            return;
        }
        catch (Exception ex)
        {
            error = ex;
        }

        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _post(() =>
        {
            try
            {
                if (generation != Generation)
                    return; // a newer navigation owns the panel now
                IsLoading = false;
                if (error != null)
                {
                    // keep the previous listing; report the failure
                    Error = error.Message;
                    ListingChanged?.Invoke();
                    return;
                }
                Error = null;
                var sameLocation = target == Location;
                if (!sameLocation)
                    UpdateHistory(history);
                Location = target;
                if (!sameLocation)
                    _directorySizes.Clear();
                else
                    foreach (var gone in _directorySizes.Keys.Except(items.Select(i => i.Name)).ToList())
                        _directorySizes.Remove(gone);
                if (Sort != sort)
                    PanelSorter.Sort(items, Sort); // the order changed while loading
                if (!sameLocation)
                    Filter = null; // a quick filter belongs to one directory
                var oldItems = Items;
                var oldCursor = CursorIndex;
                _unfiltered = items;
                Items = ApplyFilter(items);
                _paintMark = null;
                Space = space;
                if (!keepSelection || !sameLocation)
                    _selection.Clear();
                else
                    _selection.IntersectWith(items.Select(i => i.Name));
                CursorIndex = FindIndex(focus) ?? (sameLocation ? NearestSurvivor(oldItems, oldCursor) : 0);
                if (!sameLocation)
                    RestartWatch(provider);
                ListingChanged?.Invoke();
                CursorChanged?.Invoke();
            }
            finally
            {
                done.TrySetResult();
            }
        });
        await done.Task.ConfigureAwait(false);
    }

    private void UpdateHistory(HistoryMove move)
    {
        var here = new HistoryEntry(Location, CurrentItem is { IsParentLink: false } c ? c.Name : null);
        switch (move)
        {
            case HistoryMove.Record:
                Push(_back, here);
                _forward.Clear();
                break;
            case HistoryMove.Back:
                _back.RemoveAt(_back.Count - 1);
                Push(_forward, here);
                break;
            case HistoryMove.Forward:
                _forward.RemoveAt(_forward.Count - 1);
                Push(_back, here);
                break;
        }
    }

    private static void Push(List<HistoryEntry> list, HistoryEntry entry)
    {
        list.Add(entry);
        if (list.Count > MaxHistory)
            list.RemoveAt(0);
    }

    private int? FindIndex(FileName? name)
    {
        if (name is not { } n)
            return null;
        for (var i = 0; i < Items.Count; i++)
            if (!Items[i].IsParentLink && Items[i].Name == n)
                return i;
        return null;
    }

    /// <summary>
    /// The cursor after a reload whose cursor item is gone (deleted, moved away): the first item of the old
    /// listing from the old cursor on that is still listed, else the nearest one before it, so the cursor stays in place.
    /// </summary>
    private int NearestSurvivor(IReadOnlyList<PanelItem> oldItems, int oldCursor)
    {
        if (Items.Count == 0)
            return 0;
        var index = new Dictionary<(FileName, bool), int>(Items.Count);
        for (var i = 0; i < Items.Count; i++)
            index.TryAdd((Items[i].Name, Items[i].IsParentLink), i);
        var start = Math.Clamp(oldCursor, 0, Math.Max(0, oldItems.Count - 1));
        for (var i = start; i < oldItems.Count; i++)
            if (index.TryGetValue((oldItems[i].Name, oldItems[i].IsParentLink), out var found))
                return found;
        for (var i = start - 1; i >= 0; i--)
            if (index.TryGetValue((oldItems[i].Name, oldItems[i].IsParentLink), out var found))
                return found;
        return Math.Clamp(oldCursor, 0, Items.Count - 1);
    }

    private void RestartWatch(IFileSystemProvider provider)
    {
        _watch?.Dispose();
        _watch = provider.Watch(Location);
        if (_watch != null)
            _watch.Changed += _ => ScheduleWatchReload();
    }

    private void ScheduleWatchReload()
    {
        // never let a watch-triggered reload supersede a navigation that is in progress
        var timer = _watchDebounce ??= new Timer(_ => _post(() =>
        {
            if (IsLoading)
                ScheduleWatchReload();
            else
                _ = ReloadAsync();
        }));
        timer.Change(WatchDebounce, Timeout.InfiniteTimeSpan);
    }

    // ---- cursor and selection ----

    public void SetCursor(int index)
    {
        _paintMark = null;
        if (Items.Count == 0)
            return;
        var clamped = Math.Clamp(index, 0, Items.Count - 1);
        if (clamped == CursorIndex)
            return;
        CursorIndex = clamped;
        CursorChanged?.Invoke();
    }

    public void MoveCursor(int delta) => SetCursor(CursorIndex + delta);

    public void SetCursorTo(FileName name)
    {
        if (FindIndex(name) is { } i)
            SetCursor(i);
    }

    /// <summary>
    /// Shift+Up/Down/PageUp/PageDown (TC): marks the items the cursor leaves while moving by <paramref name="delta"/>.
    /// The first Shift move decides from the starting item: unmarked → the passed items get marked,
    /// marked → they get unmarked; moving back does not undo. At the edge of the list the cursor item itself is set.
    /// </summary>
    [Requirement("P07")]
    public void MarkAndMove(int delta)
    {
        if (Items.Count == 0)
            return;
        var target = Math.Clamp(CursorIndex + delta, 0, Items.Count - 1);
        Paint(CursorIndex, target, includeTarget: target == CursorIndex);
    }

    /// <summary>Shift+Home/End (TC): marks (or unmarks, see <see cref="MarkAndMove"/>) up to and including <paramref name="index"/>.</summary>
    [Requirement("P07")]
    public void MarkTo(int index)
    {
        if (Items.Count == 0)
            return;
        Paint(CursorIndex, Math.Clamp(index, 0, Items.Count - 1), includeTarget: true);
    }

    /// <summary>Shift released: the next Shift move decides again whether it marks or unmarks.</summary>
    public void EndMarkPaint() => _paintMark = null;

    private void Paint(int from, int target, bool includeTarget)
    {
        var start = Math.Clamp(from, 0, Items.Count - 1);
        _paintMark ??= !IsSelected(Items[start]);
        var mark = _paintMark.Value;
        var step = target >= start ? 1 : -1;
        var end = includeTarget ? target + step : target;
        for (var i = start; i != end; i += step)
            SetMark(Items[i], mark);
        CursorIndex = target;
        CursorChanged?.Invoke();
    }

    private void SetMark(PanelItem item, bool mark)
    {
        if (item.IsParentLink)
            return;
        if (mark)
            _selection.Add(item.Name);
        else
            _selection.Remove(item.Name);
    }

    /// <summary>Ctrl+click: the cursor goes to <paramref name="index"/> and that item's mark is toggled.</summary>
    [Requirement("P07")]
    public void ToggleMarkAt(int index)
    {
        if (index < 0 || index >= Items.Count)
            return;
        _paintMark = null;
        CursorIndex = index;
        if (Items[index] is { IsParentLink: false } item && !_selection.Remove(item.Name))
            _selection.Add(item.Name);
        CursorChanged?.Invoke();
    }

    /// <summary>Shift+click: marks every item from the cursor to <paramref name="index"/> (both included) and moves the cursor there.</summary>
    [Requirement("P07")]
    public void MarkRange(int index)
    {
        if (index < 0 || index >= Items.Count)
            return;
        _paintMark = null;
        var from = Math.Clamp(CursorIndex, 0, Items.Count - 1);
        for (var i = Math.Min(from, index); i <= Math.Max(from, index); i++)
            SetMark(Items[i], true);
        CursorIndex = index;
        CursorChanged?.Invoke();
    }

    /// <summary>Insert: toggles the selection of the item under the cursor and moves down.</summary>
    public void ToggleSelectionAndAdvance()
    {
        _paintMark = null;
        if (CurrentItem is { IsParentLink: false } item && !_selection.Remove(item.Name))
            _selection.Add(item.Name);
        if (CursorIndex < Items.Count - 1)
            CursorIndex++;
        CursorChanged?.Invoke();
    }

    public bool IsSelected(PanelItem item) => !item.IsParentLink && _selection.Contains(item.Name);

    /// <summary>Space (TC): toggles the mark of the cursor item without moving.</summary>
    public void ToggleSelection()
    {
        _paintMark = null;
        if (CurrentItem is { IsParentLink: false } item && !_selection.Remove(item.Name))
            _selection.Add(item.Name);
        CursorChanged?.Invoke();
    }

    /// <summary>P07: marks (or unmarks) the items matching the mask; directories only when asked.</summary>
    [Requirement("P07")]
    public int SelectByMask(FileMask mask, bool select, bool includeDirectories = false)
    {
        var changed = 0;
        foreach (var item in Items)
        {
            if (item.IsParentLink || (item.IsDirectoryLike && !includeDirectories) || !mask.IsMatch(item.Name))
                continue;
            if (select ? _selection.Add(item.Name) : _selection.Remove(item.Name))
                changed++;
        }
        CursorChanged?.Invoke();
        return changed;
    }

    /// <summary>P07: inverts the marking of the files (directories too when asked).</summary>
    [Requirement("P07")]
    public void InvertSelection(bool includeDirectories = false)
    {
        foreach (var item in Items)
        {
            if (item.IsParentLink || (item.IsDirectoryLike && !includeDirectories))
                continue;
            if (!_selection.Remove(item.Name))
                _selection.Add(item.Name);
        }
        CursorChanged?.Invoke();
    }

    /// <summary>P07: marks every file (and directory) of the listing.</summary>
    public void SelectAll(bool includeDirectories = true)
    {
        _paintMark = null;
        foreach (var item in Items)
            if (!item.IsParentLink && (includeDirectories || !item.IsDirectoryLike))
                _selection.Add(item.Name);
        CursorChanged?.Invoke();
    }

    /// <summary>P07: marks the files with the extension of the cursor item.</summary>
    public void SelectSameExtension()
    {
        if (CurrentItem is not { IsParentLink: false } current)
            return;
        var ext = current.Name.Extension;
        foreach (var item in Items)
            if (!item.IsParentLink && !item.IsDirectoryLike
                && string.Equals(item.Name.Extension, ext, StringComparison.CurrentCultureIgnoreCase))
                _selection.Add(item.Name);
        CursorChanged?.Invoke();
    }

    /// <summary>Clears the marking; it can be brought back with <see cref="RestoreSelection"/>.</summary>
    public void ClearSelection()
    {
        _paintMark = null;
        if (_selection.Count > 0)
            _savedSelection = [.. _selection];
        _selection.Clear();
        CursorChanged?.Invoke();
    }

    /// <summary>P07: restores the marking cleared last (by the user or after an operation).</summary>
    [Requirement("P07")]
    public void RestoreSelection()
    {
        foreach (var name in _savedSelection)
            if (Items.Any(i => !i.IsParentLink && i.Name == name))
                _selection.Add(name);
        CursorChanged?.Invoke();
    }

    /// <summary>P07: marks the given names (e.g. the other panel's selection).</summary>
    public void Select(IEnumerable<FileName> names)
    {
        var present = Items.Where(i => !i.IsParentLink).Select(i => i.Name).ToHashSet();
        foreach (var name in names)
            if (present.Contains(name))
                _selection.Add(name);
        CursorChanged?.Invoke();
    }

    /// <summary>Unmarks the given names (e.g. the items an operation processed); the previous marking can be restored.</summary>
    public void Unselect(IEnumerable<FileName> names)
    {
        var before = _selection.Count;
        var saved = _selection.ToHashSet();
        _selection.ExceptWith(names);
        if (_selection.Count == before)
            return;
        _savedSelection = saved;
        CursorChanged?.Invoke();
    }

    /// <summary>P08: stores a computed directory size for display and the selection total.</summary>
    public void SetDirectorySize(FileName name, long bytes)
    {
        _directorySizes[name] = bytes;
        CursorChanged?.Invoke();
    }

    /// <summary>The operation sources: the selection, or the item under the cursor when nothing is selected.</summary>
    public IReadOnlyList<FileRef> GetOperationSources()
    {
        var selected = Items.Where(IsSelected).Select(i => i.RefIn(Location)).ToList();
        if (selected.Count > 0)
            return selected;
        return CurrentItem is { IsParentLink: false } c ? [c.RefIn(Location)] : [];
    }

    public void Dispose()
    {
        _loadCts?.Cancel();
        _watch?.Dispose();
        _watchDebounce?.Dispose();
    }
}

/// <summary>A visited location and the item the cursor was on.</summary>
public sealed record HistoryEntry(Location Location, FileName? Focus);

public enum TabLock
{
    None,
    /// <summary>The tab stays in its directory; other targets open in a new tab.</summary>
    Locked,
    /// <summary>The tab may go into subdirectories of its locked directory, but not above it.</summary>
    AllowSubdirectories,
}
