using RavenCommander.Core.Localization;
using Avalonia.Input;
using Avalonia.Interactivity;
using KD.Avalonia.Rice.Controls;
using KD.Avalonia.Rice.Controls.Diffs;
using RavenCommander.Core.Providers;
using RavenCommander.Desktop.Services;
using RavenCommander.Desktop.ViewModels;

namespace RavenCommander.Desktop.Views;

/// <summary>S05: the file comparison window.</summary>
public partial class DiffWindow : RiceWindow
{
    public DiffWindow()
    {
        InitializeComponent();
        AddHandler(KeyDownEvent, OnKey, RoutingStrategies.Tunnel);
        Closing += async (_, e) =>
        {
            if (Vm is { HasChanges: true } vm && !_confirmedClose)
            {
                e.Cancel = true;
                if (await new RiceDialogService(this).ConfirmAsync(Loc.T("Close"), Loc.T("The merged changes have not been saved. Close anyway?")))
                {
                    _confirmedClose = true;
                    Close();
                }
            }
        };
    }

    private bool _confirmedClose;
    private DiffViewModel? Vm => DataContext as DiffViewModel;

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (Vm is { } vm)
            vm.Confirm = (title, message) => new RiceDialogService(this).ConfirmAsync(title, message);
    }

    private void Take(bool toRight)
    {
        if (Vm is not { } vm)
            return;
        var index = Math.Max(0, Diff.CurrentChange);
        vm.Take(index, toRight);
        Avalonia.Threading.Dispatcher.UIThread.Post(() => Diff.GoToChange(Math.Min(index, Math.Max(0, vm.Changes().Count - 1))),
            Avalonia.Threading.DispatcherPriority.Background);
    }

    private void OnPrevious(object? sender, RoutedEventArgs e) => Diff.PreviousChange();
    private void OnNext(object? sender, RoutedEventArgs e) => Diff.NextChange();
    private void OnTakeRight(object? sender, RoutedEventArgs e) => Take(toRight: true);
    private void OnTakeLeft(object? sender, RoutedEventArgs e) => Take(toRight: false);
    private void OnModeChanged(object? sender, RoutedEventArgs e) =>
        Diff.ViewMode = InlineBox.IsChecked == true ? DiffViewMode.Inline : DiffViewMode.SideBySide;

    private async void OnSave(object? sender, RoutedEventArgs e)
    {
        if (Vm is not { } vm)
            return;
        try
        {
            await vm.SaveAsync();
        }
        catch (Exception ex) when (ex is FileSystemException or IOException)
        {
            vm.StatusText = ex.Message;
        }
    }

    private void OnKey(object? sender, KeyEventArgs e)
    {
        var shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        e.Handled = true;
        switch (e.Key)
        {
            case Key.F7 when shift: Diff.PreviousChange(); break;
            case Key.F7: Diff.NextChange(); break;
            case Key.Right when e.KeyModifiers == KeyModifiers.Alt: Take(toRight: true); break;
            case Key.Left when e.KeyModifiers == KeyModifiers.Alt: Take(toRight: false); break;
            case Key.S when e.KeyModifiers == KeyModifiers.Control: OnSave(null, new RoutedEventArgs()); break;
            case Key.Escape: Close(); break;
            default: e.Handled = false; break;
        }
    }
}
