using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;

namespace RavenCommander.Desktop.Views;

/// <summary>P04: the directory tree panel.</summary>
public partial class TreePanelView : UserControl
{
    public TreePanelView() => InitializeComponent();

    public TreeView TreeControl => Tree;

    /// <summary>Moves the keyboard into the tree, onto the selected directory.</summary>
    public void FocusTree()
    {
        if (Tree.SelectedItem is { } item && Tree.TreeContainerFromItem(item) is { } container)
            container.Focus(NavigationMethod.Tab);
        else
            Tree.Focus(NavigationMethod.Tab);
    }

    private void OnSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        // the selected directory may be deep in a freshly expanded branch: show it once laid out
        if (Tree.SelectedItem is { } item)
            Dispatcher.UIThread.Post(() => Tree.TreeContainerFromItem(item)?.BringIntoView(), DispatcherPriority.Background);
    }
}
