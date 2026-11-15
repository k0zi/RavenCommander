using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RavenCommander.Core;
using RavenCommander.Core.Locations;
using RavenCommander.Core.Panels;

namespace RavenCommander.Desktop.ViewModels;

/// <summary>One side of the window: its directory tabs (P03) and the one shown.</summary>
public sealed partial class PanelSideViewModel : ObservableObject, IDisposable
{
    private readonly Func<Location, PanelViewModel> _create;
    private readonly Stack<(Location Location, string? Title, TabLock Lock)> _closed = new();
    private bool _isActive;

    public PanelSideViewModel(string side, Func<Location, PanelViewModel> create, Location initial)
    {
        Side = side;
        _create = create;
        var first = Add(initial, index: 0);
        Current = first;
        first.IsCurrentTab = true;
    }

    public string Side { get; }
    public ObservableCollection<PanelViewModel> Tabs { get; } = [];

    [ObservableProperty]
    public partial PanelViewModel Current { get; private set; }

    public bool HasMultipleTabs => Tabs.Count > 1;

    /// <summary>P04: information or quick view shown instead of this side's file list; null shows the list.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsList))]
    public partial PreviewViewModel? Preview { get; set; }

    /// <summary>P04: a directory tree shown instead of this side's file list.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsList))]
    public partial DirectoryTreeViewModel? Tree { get; set; }

    /// <summary>The file list is shown (no preview, no tree).</summary>
    public bool ShowsList => Preview is null && Tree is null;
    public bool CanReopen => _closed.Count > 0;

    /// <summary>Raised when another tab became the shown one.</summary>
    public event Action? CurrentChanged;

    public bool IsActive
    {
        get => _isActive;
        set
        {
            _isActive = value;
            foreach (var t in Tabs)
                t.IsActive = value && t == Current;
            OnPropertyChanged();
        }
    }

    private PanelViewModel Add(Location location, int index)
    {
        var tab = _create(location);
        tab.Model.NavigationBlocked += (target, focus) => _ = OpenTabAsync(target, focus);
        Tabs.Insert(index, tab);
        OnPropertyChanged(nameof(HasMultipleTabs));
        return tab;
    }

    public void Select(PanelViewModel tab)
    {
        if (tab == Current || !Tabs.Contains(tab))
            return;
        Current.IsCurrentTab = false;
        Current.IsActive = false;
        Current = tab;
        tab.IsCurrentTab = true;
        tab.IsActive = _isActive;
        CurrentChanged?.Invoke();
    }

    [RelayCommand]
    private void SelectTab(PanelViewModel? tab)
    {
        if (tab != null)
            Select(tab);
    }

    /// <summary>Opens <paramref name="location"/> in a new tab right after the current one, with its view settings.</summary>
    [Requirement("P03")]
    public async Task<PanelViewModel> OpenTabAsync(Location location, FileName? focus = null, bool select = true)
    {
        var tab = Add(location, Tabs.IndexOf(Current) + 1);
        tab.Model.CopyViewSettings(Current.Model);
        tab.CopyViewFrom(Current);
        if (select)
            Select(tab);
        await tab.NavigateAsync(location, focus);
        return tab;
    }

    [Requirement("P03")]
    public void Close(PanelViewModel tab)
    {
        if (Tabs.Count <= 1)
            return;
        var index = Tabs.IndexOf(tab);
        if (index < 0)
            return;
        _closed.Push((tab.Location, tab.CustomTitle, tab.Model.Lock));
        if (tab == Current)
            Select(Tabs[index + 1 < Tabs.Count ? index + 1 : index - 1]);
        Tabs.RemoveAt(index);
        tab.Dispose();
        OnPropertyChanged(nameof(HasMultipleTabs));
        OnPropertyChanged(nameof(CanReopen));
    }

    [Requirement("P03")]
    public async Task ReopenClosedAsync()
    {
        if (!_closed.TryPop(out var closed))
            return;
        var tab = await OpenTabAsync(closed.Location);
        tab.CustomTitle = closed.Title;
        tab.Model.SetLock(closed.Lock);
        OnPropertyChanged(nameof(CanReopen));
    }

    public void SelectRelative(int delta)
    {
        if (Tabs.Count < 2)
            return;
        var i = (Tabs.IndexOf(Current) + delta + Tabs.Count) % Tabs.Count;
        Select(Tabs[i]);
    }

    /// <summary>Replaces all tabs (loading a tab set); the first given tab becomes current unless <paramref name="currentIndex"/> says otherwise.</summary>
    public async Task ReplaceTabsAsync(IReadOnlyList<(Location Location, string? Title, TabLock Lock)> tabs, int currentIndex)
    {
        if (tabs.Count == 0)
            return;
        var old = Tabs.ToList();
        var created = new List<PanelViewModel>();
        foreach (var t in tabs)
        {
            var tab = Add(t.Location, Tabs.Count);
            tab.Model.CopyViewSettings(Current.Model);
        tab.CopyViewFrom(Current);
            tab.CustomTitle = t.Title;
            created.Add(tab);
        }
        Select(created[Math.Clamp(currentIndex, 0, created.Count - 1)]);
        foreach (var o in old)
        {
            Tabs.Remove(o);
            o.Dispose();
        }
        OnPropertyChanged(nameof(HasMultipleTabs));
        await Task.WhenAll(created.Select(c => c.NavigateAsync(tabs[created.IndexOf(c)].Location)));
        for (var i = 0; i < created.Count; i++)
            created[i].Model.SetLock(tabs[i].Lock);
    }

    public void Dispose()
    {
        foreach (var t in Tabs)
            t.Dispose();
    }
}
