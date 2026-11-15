using RavenCommander.Core.Localization;
using Avalonia.Input;
using Avalonia.Interactivity;
using KD.Avalonia.Rice.Controls;
using RavenCommander.Desktop.Services;
using RavenCommander.Desktop.ViewModels;

namespace RavenCommander.Desktop.Views;

/// <summary>S06: the synchronisation window (Ctrl+Shift+Y).</summary>
public partial class SyncWindow : RiceWindow
{
    public SyncWindow()
    {
        InitializeComponent();
        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                Close();
                e.Handled = true;
            }
            else if (e.Key == Key.F5)
            {
                OnCompare(null, new RoutedEventArgs());
                e.Handled = true;
            }
        }, RoutingStrategies.Tunnel);
        Opened += (_, _) => OnCompare(null, new RoutedEventArgs());
    }

    private SyncViewModel? Vm => DataContext as SyncViewModel;

    private async void OnCompare(object? sender, RoutedEventArgs e)
    {
        if (Vm is { } vm)
            await vm.CompareAsync();
    }

    private async void OnRun(object? sender, RoutedEventArgs e)
    {
        if (Vm is { } vm && await new RiceDialogService(this).ConfirmAsync(Loc.T("Synchronize"), vm.StatusText + Loc.T("\n\nExecute the plan?")))
            await vm.RunAsync();
    }

    private async void OnSaveProfile(object? sender, RoutedEventArgs e)
    {
        if (Vm is { } vm && await new RiceDialogService(this).PromptAsync(Loc.T("Save profile"), Loc.T("Sync profile name:"), "profil") is { Length: > 0 } name)
            vm.SaveProfile(name.Trim());
    }

    private async void OnLoadProfile(object? sender, RoutedEventArgs e)
    {
        if (Vm is not { } vm || vm.ProfileNames.Count == 0)
            return;
        if (await new RiceDialogService(this).ChooseAsync(Loc.T("Load profile"), Loc.T("Sync profile:"), vm.ProfileNames) is { } i)
        {
            vm.LoadProfile(vm.ProfileNames[i]);
            await vm.CompareAsync();
        }
    }
}
