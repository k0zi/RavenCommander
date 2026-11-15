using RavenCommander.Core.Localization;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using KD.Avalonia.Rice.Controls;
using KD.Avalonia.Rice.Controls.Markdowns;
using RavenCommander.Desktop.ViewModels;

namespace RavenCommander.Desktop.Views;

/// <summary>U04: the help (Markdown), opened at the section that belongs to where F1 was pressed.</summary>
public sealed class HelpWindow : RiceWindow
{
    private readonly MarkdownView _view;

    public HelpWindow()
    {
        Title = Loc.T("RavenCommander help");
        Width = 860;
        Height = 760;
        _view = new MarkdownView { Markdown = MainViewModel.HelpText(), Margin = new Avalonia.Thickness(12) };
        Content = _view;
        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key is Key.Escape or Key.F1)
            {
                Close();
                e.Handled = true;
            }
        }, RoutingStrategies.Tunnel);
    }

    public void ScrollTo(string anchor) =>
        Avalonia.Threading.Dispatcher.UIThread.Post(() => _view.ScrollToHeading(anchor), Avalonia.Threading.DispatcherPriority.Background);
}
