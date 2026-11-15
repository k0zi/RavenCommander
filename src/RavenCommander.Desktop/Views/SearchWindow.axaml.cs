using RavenCommander.Core.Localization;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using KD.Avalonia.Rice.Controls;
using RavenCommander.Desktop.Services;
using RavenCommander.Desktop.ViewModels;

namespace RavenCommander.Desktop.Views;

/// <summary>S01–S03: the search window (Alt+F7). Enter starts, Esc stops a running search or closes the window.</summary>
public partial class SearchWindow : RiceWindow
{
    public SearchWindow()
    {
        InitializeComponent();
        AddHandler(KeyDownEvent, OnKey, RoutingStrategies.Tunnel);
        Opened += (_, _) => NameBox.Focus();
        Closed += (_, _) => (DataContext as SearchViewModel)?.Stop();
    }

    private SearchViewModel? Vm => DataContext as SearchViewModel;

    private void OnKey(object? sender, KeyEventArgs e)
    {
        if (Vm is not { } vm)
            return;
        if (e.Key == Key.Escape)
        {
            if (vm.IsRunning)
                vm.Stop();
            else
                Close();
            e.Handled = true;
        }
        else if (e.Key == Key.Enter && e.Source is not ListBoxItem && !ReferenceEquals(e.Source, ResultList))
        {
            _ = vm.StartAsync();
            e.Handled = true;
        }
        else if (e.Key == Key.Enter)
        {
            vm.GoToCommand.Execute(null);
            Close();
            e.Handled = true;
        }
    }

    private void OnResultDoubleTapped(object? sender, TappedEventArgs e)
    {
        Vm?.GoToCommand.Execute(null);
        Close();
    }

    private async void OnSaveTemplate(object? sender, RoutedEventArgs e)
    {
        if (Vm is not { } vm)
            return;
        var name = await new RiceDialogService(this).PromptAsync(Loc.T("Save template"), Loc.T("Search template name:"), vm.NamePattern);
        if (!string.IsNullOrWhiteSpace(name))
            vm.SaveTemplate(name.Trim());
    }

    private async void OnLoadTemplate(object? sender, RoutedEventArgs e)
    {
        if (Vm is not { } vm || vm.TemplateNames.Count == 0)
            return;
        var choice = await new RiceDialogService(this).ChooseAsync(Loc.T("Load template"), Loc.T("Search template:"), vm.TemplateNames);
        if (choice is { } i)
            vm.LoadTemplate(vm.TemplateNames[i]);
    }
}
