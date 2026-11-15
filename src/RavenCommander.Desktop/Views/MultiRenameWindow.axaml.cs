using RavenCommander.Core.Localization;
using Avalonia.Input;
using Avalonia.Interactivity;
using KD.Avalonia.Rice.Controls;
using RavenCommander.Desktop.ViewModels;

namespace RavenCommander.Desktop.Views;

/// <summary>F07: the batch rename window (Ctrl+M).</summary>
public partial class MultiRenameWindow : RiceWindow
{
    public MultiRenameWindow()
    {
        InitializeComponent();
        Opened += (_, _) =>
        {
            NameBox.Focus();
            NameBox.SelectAll();
        };
        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                Close();
                e.Handled = true;
            }
            else if (e.Key == Key.F2)
            {
                OnTemplates(null, new RoutedEventArgs());
                e.Handled = true;
            }
            else if (e.Key == Key.F3)
            {
                OnEditNames(null, new RoutedEventArgs());
                e.Handled = true;
            }
            else if (e.Key == Key.Enter)
            {
                OnExecute(null, new RoutedEventArgs());
                e.Handled = true;
            }
        }, RoutingStrategies.Tunnel);
    }

    private MultiRenameViewModel? Vm => DataContext as MultiRenameViewModel;

    private async void OnExecute(object? sender, RoutedEventArgs e)
    {
        if (Vm is { } vm)
            await vm.ExecuteAsync();
    }

    private async void OnUndo(object? sender, RoutedEventArgs e)
    {
        if (Vm is { } vm)
            await vm.UndoAsync();
    }

    private void OnClose(object? sender, RoutedEventArgs e) => Close();

    private async void OnEditNames(object? sender, RoutedEventArgs e)
    {
        if (Vm is { } vm)
            await vm.EditNamesAsync();
    }

    /// <summary>F2: load, save or delete a saved rule.</summary>
    private async void OnTemplates(object? sender, RoutedEventArgs e)
    {
        if (Vm is not { } vm)
            return;
        var dialogs = new Services.RiceDialogService(this);
        var names = vm.TemplateNames;
        var items = new List<string> { Loc.T("Save current rule…") };
        items.AddRange(names.Select(n => Loc.T("Load: ") + n));
        items.AddRange(names.Select(n => Loc.T("Delete: ") + n));
        if (await dialogs.ChooseAsync(Loc.T("Rename templates"), Loc.T("Template:"), items) is not { } i)
            return;
        if (i == 0)
        {
            if (await dialogs.PromptAsync(Loc.T("Save template"), Loc.T("Name:"), string.Empty) is { Length: > 0 } name)
                vm.SaveTemplate(name);
        }
        else if (i <= names.Count)
            vm.LoadTemplate(names[i - 1]);
        else
            vm.DeleteTemplate(names[i - 1 - names.Count]);
    }
}
