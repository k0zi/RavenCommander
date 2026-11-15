using RavenCommander.Core.Localization;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using KD.Avalonia.Rice.Controls;
using RavenCommander.Core.Providers;
using RavenCommander.Desktop.Services;
using RavenCommander.Desktop.ViewModels;

namespace RavenCommander.Desktop.Views;

/// <summary>V05: the hex editor window: arrows move, hex digits change the byte under the cursor, Ctrl+S writes (after asking), Ctrl+Z drops the changes.</summary>
public sealed class HexEditorWindow : RiceWindow
{
    private readonly ItemsControl _lines = new() { FontFamily = new FontFamily("monospace"), FontSize = 13, Margin = new Avalonia.Thickness(10, 4) };
    private readonly TextBlock _status = new() { Margin = new Avalonia.Thickness(10, 4) };

    public HexEditorWindow()
    {
        Width = 820;
        Height = 640;
        var help = new TextBlock
        {
            Text = Loc.T("Arrows, PageUp/PageDown: move · 0–9, A–F: overwrite byte · Ctrl+S: write to file · Ctrl+Z: discard changes · Esc: close"),
            Margin = new Avalonia.Thickness(10, 4),
            FontSize = 12,
            Opacity = 0.7,
            TextWrapping = TextWrapping.Wrap,
        };
        var panel = new DockPanel();
        DockPanel.SetDock(help, Dock.Top);
        DockPanel.SetDock(_status, Dock.Bottom);
        panel.Children.Add(help);
        panel.Children.Add(_status);
        panel.Children.Add(_lines);
        Content = panel;
        Focusable = true;
        AddHandler(KeyDownEvent, OnKey, RoutingStrategies.Tunnel);
        AddHandler(TextInputEvent, OnText, RoutingStrategies.Tunnel);
        SizeChanged += (_, _) =>
        {
            if (Vm is { } vm)
            {
                vm.PageRows = Math.Max(4, (int)((Bounds.Height - 90) / 18));
                vm.Refresh();
            }
        };
        Closed += (_, _) => Vm?.Dispose();
    }

    private HexEditorViewModel? Vm => DataContext as HexEditorViewModel;

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (Vm is not { } vm)
            return;
        vm.Confirm = (title, message) => new RiceDialogService(this).ConfirmAsync(title, message);
        vm.PropertyChanged += (_, _) => Update(vm);
        Update(vm);
    }

    private void Update(HexEditorViewModel vm)
    {
        Title = vm.Title;
        _lines.ItemsSource = vm.Lines;
        _status.Text = vm.StatusText;
    }

    private async void OnKey(object? sender, KeyEventArgs e)
    {
        if (Vm is not { } vm)
            return;
        var ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control);
        e.Handled = true;
        switch (e.Key)
        {
            case Key.Left: vm.Move(-1); break;
            case Key.Right: vm.Move(1); break;
            case Key.Up: vm.Move(-HexEditorViewModel.Width); break;
            case Key.Down: vm.Move(HexEditorViewModel.Width); break;
            case Key.PageUp: vm.Move(-HexEditorViewModel.Width * vm.PageRows); break;
            case Key.PageDown: vm.Move(HexEditorViewModel.Width * vm.PageRows); break;
            case Key.Home when ctrl: vm.Move(-vm.Cursor); break;
            case Key.End when ctrl: vm.Move(vm.Length); break;
            case Key.Z when ctrl: vm.Undo(); break;
            case Key.S when ctrl:
                try
                {
                    await vm.SaveAsync();
                }
                catch (Exception ex) when (ex is FileSystemException or IOException or UnauthorizedAccessException)
                {
                    await new RiceDialogService(this).ConfirmAsync(Loc.T("Error"), ex.Message);
                }
                break;
            case Key.Escape:
                if (vm.Changes.Count == 0 || await new RiceDialogService(this).ConfirmAsync(Loc.T("Close"), Loc.T("The changes have not been written to the file. Close anyway?")))
                    Close();
                break;
            default:
                e.Handled = false;
                break;
        }
    }

    private void OnText(object? sender, TextInputEventArgs e)
    {
        if (Vm is { } vm && e.Text is { Length: 1 } t && vm.TypeHex(t[0]))
            e.Handled = true;
    }
}
