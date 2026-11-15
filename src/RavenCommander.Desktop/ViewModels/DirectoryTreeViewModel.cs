using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using RavenCommander.Core;
using RavenCommander.Core.Locations;
using RavenCommander.Core.Providers;

namespace RavenCommander.Desktop.ViewModels;

/// <summary>A directory in the tree panel; its subdirectories are listed when it is first expanded.</summary>
public sealed partial class DirectoryNode : ObservableObject
{
    private readonly DirectoryTreeViewModel _tree;
    private Task? _loading;

    internal DirectoryNode(DirectoryTreeViewModel tree, Location location, bool placeholder = false)
    {
        _tree = tree;
        Location = location;
        IsPlaceholder = placeholder;
        if (!placeholder)
            Children.Add(new DirectoryNode(tree, location, placeholder: true)); // shows the expander until loaded
    }

    public Location Location { get; }
    public bool IsPlaceholder { get; }
    public string Name => IsPlaceholder ? "…" : Location.Name?.Display ?? Location.Root;
    public ObservableCollection<DirectoryNode> Children { get; } = [];

    [ObservableProperty]
    public partial bool IsExpanded { get; set; }

    partial void OnIsExpandedChanged(bool value)
    {
        if (value)
            _ = LoadAsync();
    }

    /// <summary>Lists the subdirectories once; later calls return the same work.</summary>
    internal Task LoadAsync() => _loading ??= LoadCoreAsync();

    private async Task LoadCoreAsync()
    {
        var names = await _tree.ListDirectoriesAsync(Location).ConfigureAwait(true);
        Children.Clear();
        foreach (var name in names)
            Children.Add(new DirectoryNode(_tree, Location.Child(name)));
    }
}

/// <summary>
/// P04: a directory tree shown instead of the passive side's list. Selecting a directory opens it in the
/// active panel, and the tree follows the active panel's location (MC tree panel).
/// </summary>
[Requirement("P04")]
public sealed partial class DirectoryTreeViewModel : ObservableObject
{
    private readonly ProviderRegistry _providers;
    private readonly Func<bool> _showHidden;
    private bool _revealing;

    public DirectoryTreeViewModel(ProviderRegistry providers, Location anyLocation, Func<bool> showHidden)
    {
        _providers = providers;
        _showHidden = showHidden;
        var root = anyLocation;
        while (root.Parent is { } p)
            root = p;
        Roots = [new DirectoryNode(this, root)];
    }

    public ObservableCollection<DirectoryNode> Roots { get; }

    [ObservableProperty]
    public partial DirectoryNode? Selected { get; set; }

    /// <summary>The user picked a directory: the active panel should open it.</summary>
    public event Action<Location>? NavigateRequested;

    partial void OnSelectedChanged(DirectoryNode? value)
    {
        if (!_revealing && value is { IsPlaceholder: false })
            NavigateRequested?.Invoke(value.Location);
    }

    /// <summary>Expands the path to <paramref name="location"/> and selects it, without navigating.</summary>
    public async Task RevealAsync(Location location)
    {
        if (Selected?.Location == location)
            return;
        var chain = new List<Location>();
        for (Location? l = location; l != null; l = l.Parent)
            chain.Add(l);
        chain.Reverse();
        var node = Roots[0];
        if (node.Location != chain[0])
            return; // another root (another provider)
        foreach (var step in chain.Skip(1))
        {
            await node.LoadAsync();
            node.IsExpanded = true;
            var next = node.Children.FirstOrDefault(c => !c.IsPlaceholder && c.Location == step);
            if (next is null)
                break; // e.g. a hidden directory while hidden ones are not listed
            node = next;
        }
        _revealing = true;
        try
        {
            Selected = node;
        }
        finally
        {
            _revealing = false;
        }
    }

    internal async Task<List<FileName>> ListDirectoriesAsync(Location directory)
    {
        var showHidden = _showHidden();
        var provider = _providers.Get(directory);
        return await Task.Run(async () =>
        {
            var names = new List<FileName>();
            try
            {
                await foreach (var batch in provider.ListAsync(directory, CancellationToken.None).ConfigureAwait(false))
                    names.AddRange(batch.Where(e => e.IsDirectoryLike && (showHidden || !e.IsHidden)).Select(e => e.Name));
            }
            catch (FileSystemException)
            {
                // unreadable: no children
            }
            names.Sort((a, b) => string.Compare(a.Display, b.Display, StringComparison.CurrentCultureIgnoreCase));
            return names;
        }).ConfigureAwait(true);
    }
}
