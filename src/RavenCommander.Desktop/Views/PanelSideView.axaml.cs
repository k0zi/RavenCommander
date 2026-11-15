using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using RavenCommander.Desktop.ViewModels;

namespace RavenCommander.Desktop.Views;

/// <summary>One side: the tab strip (P03) and the panel of the current tab.</summary>
public partial class PanelSideView : UserControl
{
    public PanelSideView()
    {
        InitializeComponent();
        // a click on a tab makes this side active before the tab is selected
        TabStrip.AddHandler(PointerPressedEvent, (_, _) =>
        {
            if (DataContext is PanelSideViewModel side && this.FindAncestorOfType<Window>()?.DataContext is MainViewModel main)
                main.Activate(side.Current);
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
    }

    public PanelView PanelView => Panel;
    public TreePanelView TreeView => TreeHost;
}
