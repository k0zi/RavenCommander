using RavenCommander.Core.Localization;
using System.Globalization;
using Avalonia.Controls;
using Avalonia.Threading;
using KD.Avalonia.Rice.Dialogs;
using RavenCommander.Core.Locations;
using RavenCommander.Core.Operations;
using RavenCommander.Core.Providers;
using RavenCommander.Desktop.ViewModels;

namespace RavenCommander.Desktop.Services;

/// <summary>Dialogs shown with <see cref="RiceDialog"/>, owned by the main window.</summary>
public sealed class RiceDialogService(Window owner) : IDialogService
{
    public async Task<string?> PromptAsync(string title, string message, string initial, int? selectLength = null)
    {
        var box = new TextBox { Text = initial, MinWidth = 440 };
        box.AttachedToVisualTree += (_, _) => Dispatcher.UIThread.Post(() =>
        {
            box.Focus();
            box.SelectionStart = 0;
            box.SelectionEnd = selectLength is { } n ? Math.Min(n, initial.Length) : initial.Length;
        }, DispatcherPriority.Input);
        var result = await RiceDialog.ShowAsync(new DialogOptions
        {
            Title = title,
            Message = message,
            Content = box,
            Width = 560,
            Buttons = [Button("OK", DialogResult.Ok, isDefault: true), Button(Loc.T("Cancel"), DialogResult.Cancel, isCancel: true)],
        }, owner);
        return Equals(result, DialogResult.Ok) ? box.Text : null;
    }

    public async Task<bool> ConfirmAsync(string title, string message)
    {
        var result = await RiceDialog.ShowAsync(new DialogOptions
        {
            Title = title,
            Message = message,
            Icon = DialogIcon.Question,
            Buttons = [Button(Loc.T("Yes"), true, isDefault: true), Button("Nem", false, isCancel: true)],
        }, owner);
        return Equals(result, true);
    }

    public async Task<(string Text, bool Option)?> PromptWithOptionAsync(string title, string message, string initial, string option, bool optionValue)
    {
        var box = new TextBox { Text = initial, MinWidth = 440 };
        var check = new CheckBox { Content = option, IsChecked = optionValue, Margin = new Avalonia.Thickness(0, 8, 0, 0) };
        box.AttachedToVisualTree += (_, _) => Dispatcher.UIThread.Post(() =>
        {
            box.Focus();
            box.SelectAll();
        }, DispatcherPriority.Input);
        var result = await RiceDialog.ShowAsync(new DialogOptions
        {
            Title = title,
            Message = message,
            Content = new StackPanel { Children = { box, check } },
            Width = 560,
            Buttons = [Button("OK", DialogResult.Ok, isDefault: true), Button(Loc.T("Cancel"), DialogResult.Cancel, isCancel: true)],
        }, owner);
        return Equals(result, DialogResult.Ok) && box.Text is { } text ? (text, check.IsChecked == true) : null;
    }

    public async Task<(string Text, bool Option)?> PasswordAsync(string title, string message, string? option = null)
    {
        var box = new TextBox { PasswordChar = '•', MinWidth = 440 };
        var check = option is null ? null : new CheckBox { Content = option, Margin = new Avalonia.Thickness(0, 8, 0, 0) };
        box.AttachedToVisualTree += (_, _) => Dispatcher.UIThread.Post(() => box.Focus(), DispatcherPriority.Input);
        var panel = new StackPanel { Children = { box } };
        if (check != null)
            panel.Children.Add(check);
        var result = await RiceDialog.ShowAsync(new DialogOptions
        {
            Title = title,
            Message = message,
            Content = panel,
            Width = 560,
            Buttons = [Button("OK", DialogResult.Ok, isDefault: true), Button(Loc.T("Cancel"), DialogResult.Cancel, isCancel: true)],
        }, owner);
        return Equals(result, DialogResult.Ok) && box.Text is { } text ? (text, check?.IsChecked == true) : null;
    }

    public async Task<int?> ChooseAsync(string title, string message, IReadOnlyList<string> items, int selectedIndex = 0)
    {
        var list = new ListBox { ItemsSource = items, SelectedIndex = Math.Clamp(selectedIndex, 0, Math.Max(0, items.Count - 1)), MaxHeight = 420, MinWidth = 440 };
        list.AttachedToVisualTree += (_, _) => Dispatcher.UIThread.Post(() =>
        {
            list.Focus();
            if (list.SelectedIndex >= 0)
                list.ScrollIntoView(list.SelectedIndex);
        }, DispatcherPriority.Input);
        var ok = Button("OK", DialogResult.Ok, isDefault: true);
        var result = await RiceDialog.ShowAsync(new DialogOptions
        {
            Title = title,
            Message = message,
            Content = list,
            Width = 600,
            Buttons = [ok, Button(Loc.T("Cancel"), DialogResult.Cancel, isCancel: true)],
        }, owner);
        return Equals(result, DialogResult.Ok) && list.SelectedIndex >= 0 ? list.SelectedIndex : null;
    }

    public async Task<bool> EditPropertiesAsync(PropertiesViewModel properties)
    {
        var result = await RiceDialog.ShowAsync(new DialogOptions
        {
            Title = Loc.T("Properties"),
            Message = properties.Header,
            Content = new Views.PropertiesView { DataContext = properties },
            Width = 620,
            Buttons = [Button(Loc.T("Apply"), DialogResult.Ok, isDefault: true), Button(Loc.T("Cancel"), DialogResult.Cancel, isCancel: true)],
        }, owner);
        return Equals(result, DialogResult.Ok);
    }

    public async Task<ConflictDecision> ResolveConflictAsync(ConflictInfo conflict)
    {
        var all = new CheckBox { Content = Loc.T("Apply to all further conflicts") };
        var message = Loc.F("The target already exists:\n{0}\n\nNew:\t{1}\nExisting:\t{2}", conflict.Target.DisplayPath, Describe(conflict.SourceEntry), Describe(conflict.TargetEntry));
        List<DialogButton> buttons = conflict.KindMismatch
            ? [Button(Loc.T("Keep both"), ConflictChoice.RenameNew, isDefault: true), Button(Loc.T("Skip"), ConflictChoice.Skip, isCancel: true)]
            :
            [
                Button(Loc.T("Overwrite"), ConflictChoice.Overwrite, isDefault: true),
                Button(Loc.T("If older"), ConflictChoice.OverwriteOlder),
                Button(Loc.T("Keep both"), ConflictChoice.RenameNew),
                Button(Loc.T("Skip"), ConflictChoice.Skip, isCancel: true),
            ];
        // F02: a shorter target may be an interrupted copy; any file can get the source appended
        if (!conflict.KindMismatch && conflict.SourceEntry.Kind == FileKind.File && conflict.TargetEntry.Kind == FileKind.File)
        {
            if (conflict.TargetEntry.Size < conflict.SourceEntry.Size)
                buttons.Insert(1, Button(Loc.T("Resume"), ConflictChoice.Resume));
            buttons.Insert(buttons.Count - 1, Button(Loc.T("Append"), ConflictChoice.Append));
        }
        buttons.Add(Button(Loc.T("Abort"), ConflictChoice.Cancel));
        var result = await RiceDialog.ShowAsync(new DialogOptions
        {
            Title = Loc.T("Conflict"),
            Message = message,
            Icon = DialogIcon.Warning,
            Content = all,
            Width = 640,
            Buttons = buttons,
        }, owner);
        return new ConflictDecision(result is ConflictChoice c ? c : ConflictChoice.Skip, all.IsChecked == true);
    }

    public async Task<ErrorChoice> ResolveErrorAsync(FileRef item, FileSystemException error)
    {
        var result = await RiceDialog.ShowAsync(new DialogOptions
        {
            Title = Loc.T("Error"),
            Message = $"{error.Message}\n\n{item.DisplayPath}",
            Icon = DialogIcon.Error,
            Width = 600,
            Buttons =
            [
                Button(Loc.T("Retry"), ErrorChoice.Retry),
                Button(Loc.T("Skip"), ErrorChoice.Skip, isDefault: true, isCancel: true),
                Button(Loc.T("Skip all"), ErrorChoice.SkipAll),
                Button(Loc.T("Abort"), ErrorChoice.Abort),
            ],
        }, owner);
        return result is ErrorChoice c ? c : ErrorChoice.Skip;
    }

    public async Task<TrashFallbackDecision> TrashUnavailableAsync(FileRef item, FileSystemException error)
    {
        var all = new CheckBox { Content = Loc.T("Apply to all such items") };
        var result = await RiceDialog.ShowAsync(new DialogOptions
        {
            Title = Loc.T("Trash not available"),
            Message = Loc.F("{0}\n\nDelete permanently? This cannot be undone.", error.Message),
            Icon = DialogIcon.Warning,
            Content = all,
            Width = 600,
            Buttons = [Button(Loc.T("Delete permanently"), true), Button(Loc.T("Skip"), false, isDefault: true, isCancel: true)],
        }, owner);
        return new TrashFallbackDecision(Equals(result, true), all.IsChecked == true);
    }

    private static string Describe(FileEntry e) => e.Kind == FileKind.Directory
        ? Loc.T("directory · ") + e.Modified.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.CurrentCulture)
        : Loc.F("{0:N0} bytes ({1}) · {2:yyyy-MM-dd HH:mm:ss}", e.Size, PanelViewModel.FormatSize(e.Size), e.Modified.ToLocalTime());

    private static DialogButton Button(string text, object result, bool isDefault = false, bool isCancel = false) =>
        new(text, result) { IsDefault = isDefault, IsAccent = isDefault, IsCancel = isCancel };
}
