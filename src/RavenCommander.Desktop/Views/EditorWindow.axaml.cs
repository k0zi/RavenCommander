using RavenCommander.Core.Localization;
using System.Globalization;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using KD.Avalonia.Rice.Controls;
using RavenCommander.Core.Locations;
using Location = RavenCommander.Core.Locations.Location;
using RavenCommander.Core.Providers;
using RavenCommander.Core.Text;
using RavenCommander.Desktop.Services;
using RavenCommander.Desktop.ViewModels;

namespace RavenCommander.Desktop.Views;

/// <summary>
/// V03/V04: the editor window. Keys: Ctrl+S save, Ctrl+Shift+S save as, Ctrl+W close, Ctrl+Tab next file,
/// Ctrl+F/Ctrl+H find/replace, F3/Shift+F3, Ctrl+G line, Ctrl+F2/F2 bookmarks, Ctrl+B bracket, Ctrl+Space
/// completion, Ctrl+] ctags, Ctrl+Shift+R/P macro, Ctrl+Shift+X filter, Alt+Q paragraph, Insert overwrite, Ctrl+E encoding.
/// </summary>
public partial class EditorWindow : RiceWindow
{
    private bool _closing;

    public EditorWindow()
    {
        InitializeComponent();
        AddHandler(KeyDownEvent, OnKey, RoutingStrategies.Tunnel);
        Code.TextArea.TextEntered += (_, e) =>
        {
            if (!string.IsNullOrEmpty(e.Text))
                Vm?.RecordTyped(e.Text);
        };
        Code.TextChanged += (_, _) => PushText();
        Code.TextArea.Caret.PositionChanged += (_, _) => PushSelection();
        Code.TextArea.SelectionChanged += (_, _) => PushSelection();
        Code.Options.EnableRectangularSelection = true;
        Code.Options.ConvertTabsToSpaces = false;
        Code.Options.HighlightCurrentLine = true;
        Opened += (_, _) => Code.TextArea.Focus();
        Closing += OnClosing;
    }

    // ---- document sync: the view model holds text, caret and selection; the editor keeps one undo history per file ----

    private readonly Dictionary<EditorDocument, AvaloniaEdit.Document.TextDocument> _documents = [];
    private EditorDocument? _shown;
    private EditorViewModel? _watched;
    private bool _syncing;

    /// <summary>The text block selected as a rectangle (Alt+drag), or null for an ordinary selection.</summary>
    public bool HasRectangularSelection => Code.TextArea.Selection is AvaloniaEdit.Editing.RectangleSelection;

    internal AvaloniaEdit.TextEditor Editor => Code;

    private void Show(EditorDocument? doc)
    {
        if (_shown is { } old)
            old.PropertyChanged -= OnDocumentChanged;
        _shown = doc;
        _syncing = true;
        try
        {
            if (doc is null)
            {
                Code.Document = new AvaloniaEdit.Document.TextDocument();
                return;
            }
            if (!_documents.TryGetValue(doc, out var text))
                _documents[doc] = text = new AvaloniaEdit.Document.TextDocument(doc.Text);
            else if (text.Text != doc.Text)
                text.Text = doc.Text;
            Code.Document = text;
            Code.SyntaxHighlighting = doc.File is { } f
                ? AvaloniaEdit.Highlighting.HighlightingManager.Instance.GetDefinitionByExtension(Path.GetExtension(f.Name.Display))
                : null;
            Code.TextArea.OverstrikeMode = doc.Overwrite;
            ApplySelection(doc);
        }
        finally
        {
            _syncing = false;
        }
        doc.PropertyChanged += OnDocumentChanged;
    }

    /// <summary>The view model changed the text (replace, filter, macro…) or moved the caret (find, go to line…).</summary>
    private void OnDocumentChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (_syncing || sender is not EditorDocument doc || doc != _shown)
            return;
        _syncing = true;
        try
        {
            switch (e.PropertyName)
            {
                case nameof(EditorDocument.Text) when Code.Document.Text != doc.Text:
                    Code.Document.Replace(0, Code.Document.TextLength, doc.Text); // one undo step
                    break;
                case nameof(EditorDocument.CaretIndex) or nameof(EditorDocument.SelectionStart) or nameof(EditorDocument.SelectionEnd):
                    ApplySelection(doc);
                    break;
                case nameof(EditorDocument.Overwrite):
                    Code.TextArea.OverstrikeMode = doc.Overwrite;
                    break;
            }
        }
        finally
        {
            _syncing = false;
        }
    }

    private void ApplySelection(EditorDocument doc)
    {
        var length = Code.Document.TextLength;
        var start = Math.Clamp(Math.Min(doc.SelectionStart, doc.SelectionEnd), 0, length);
        var end = Math.Clamp(Math.Max(doc.SelectionStart, doc.SelectionEnd), 0, length);
        if (end > start)
            Code.Select(start, end - start);
        else
            Code.TextArea.ClearSelection();
        Code.CaretOffset = Math.Clamp(doc.CaretIndex, 0, length);
        var line = Code.Document.GetLineByOffset(Code.CaretOffset).LineNumber;
        Code.ScrollToLine(line);
    }

    private void PushText()
    {
        if (_syncing || _shown is not { } doc)
            return;
        _syncing = true;
        try
        {
            doc.Text = Code.Text;
        }
        finally
        {
            _syncing = false;
        }
        PushSelection();
    }

    private void PushSelection()
    {
        if (_syncing || _shown is not { } doc)
            return;
        _syncing = true;
        try
        {
            var selection = Code.TextArea.Selection;
            var segment = selection.SurroundingSegment;
            doc.SelectionStart = selection.IsEmpty || segment is null ? Code.CaretOffset : segment.Offset;
            doc.SelectionEnd = selection.IsEmpty || segment is null ? Code.CaretOffset : segment.EndOffset;
            doc.CaretIndex = Code.CaretOffset;
        }
        finally
        {
            _syncing = false;
        }
        Vm?.UpdateStatus();
    }

    private void OnViewModelChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(EditorViewModel.Current))
            Show(Vm?.Current);
        if (e.PropertyName == nameof(EditorViewModel.Current) || e.PropertyName == null)
            foreach (var gone in _documents.Keys.Where(d => Vm?.Documents.Contains(d) != true).ToList())
                _documents.Remove(gone);
    }

    private EditorViewModel? Vm => DataContext as EditorViewModel;
    private RiceDialogService Dialogs => new(this);

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_watched is { } old)
            old.PropertyChanged -= OnViewModelChanged;
        _watched = Vm;
        if (Vm is { } vm)
        {
            vm.Confirm = (title, message) => Dialogs.ConfirmAsync(title, message);
            vm.PropertyChanged += OnViewModelChanged;
        }
        Show(Vm?.Current);
    }

    private void OnTabClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: EditorDocument doc } && Vm is { } vm)
        {
            vm.Current = doc;
            Code.TextArea.Focus();
        }
    }

    private async void OnClosing(object? sender, WindowClosingEventArgs e)
    {
        if (_closing || Vm is not { } vm || !vm.Documents.Any(d => d.IsModified))
            return;
        e.Cancel = true;
        foreach (var doc in vm.Documents.ToList())
            if (!await vm.CloseAsync(doc))
                return;
        _closing = true;
        Close();
    }

    private async void OnKey(object? sender, KeyEventArgs e)
    {
        if (Vm is not { } vm)
            return;
        var ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control);
        var shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        var alt = e.KeyModifiers.HasFlag(KeyModifiers.Alt);
        var inFind = e.Source is TextBox;
        e.Handled = true;
        try
        {
            switch (e.Key)
            {
                case Key.S when ctrl && shift:
                    await SaveAsAsync(vm);
                    break;
                case Key.S when ctrl:
                    await vm.SaveAsync();
                    break;
                case Key.W when ctrl:
                    if (vm.Current is { } d && await vm.CloseAsync(d) && vm.Documents.Count == 0)
                    {
                        _closing = true;
                        Close();
                    }
                    break;
                case Key.Tab when ctrl:
                    if (vm.Documents.Count > 1 && vm.Current is { } cur)
                        vm.Current = vm.Documents[(vm.Documents.IndexOf(cur) + (shift ? vm.Documents.Count - 1 : 1)) % vm.Documents.Count];
                    break;
                case Key.F when ctrl && shift:
                case Key.X when ctrl && shift:
                    if (await Dialogs.PromptAsync(Loc.T("Filter"), Loc.T("Command to pipe the selection (or the whole text) through:"), "sort") is { Length: > 0 } command)
                        await vm.FilterAsync(command);
                    break;
                case Key.F when ctrl:
                case Key.H when ctrl:
                    vm.IsFindBarVisible = true;
                    FindBox.Focus();
                    FindBox.SelectAll();
                    break;
                case Key.Enter when inFind:
                case Key.F3:
                    vm.FindNext(backward: shift);
                    break;
                case Key.Escape:
                    if (vm.IsFindBarVisible)
                    {
                        vm.IsFindBarVisible = false;
                        Code.TextArea.Focus();
                    }
                    else
                    {
                        Close();
                    }
                    break;
                case Key.G when ctrl:
                    if (await Dialogs.PromptAsync(Loc.T("Go to"), Loc.T("Line:"), vm.Current?.CurrentLine.ToString(CultureInfo.CurrentCulture) ?? "1") is { } l
                        && int.TryParse(l, NumberStyles.None, CultureInfo.CurrentCulture, out var line))
                        vm.GoToLine(line);
                    break;
                case Key.F2 when ctrl:
                    vm.ToggleBookmark();
                    break;
                case Key.F2:
                    vm.NextBookmark();
                    break;
                case Key.B when ctrl:
                    vm.JumpToMatchingBracket();
                    break;
                case Key.Space when ctrl:
                    var words = vm.CompletionsAtCaret();
                    if (words.Count > 0 && await Dialogs.ChooseAsync(Loc.T("Completion"), Loc.T("Word:"), words) is { } i)
                        vm.Complete(words[i]);
                    break;
                case Key.OemCloseBrackets when ctrl:
                    await vm.GoToTagAsync();
                    break;
                case Key.R when ctrl && shift:
                    vm.ToggleRecording();
                    break;
                case Key.P when ctrl && shift:
                    vm.PlayMacro();
                    break;
                case Key.Q when alt:
                    vm.WrapParagraph();
                    break;
                case Key.Insert when !ctrl && !shift:
                    if (vm.Current is { } doc)
                    {
                        doc.Overwrite = !doc.Overwrite;
                        vm.UpdateStatus();
                    }
                    break;
                case Key.E when ctrl:
                    await ChangeEncodingAsync(vm);
                    break;
                case Key.Back when !inFind:
                    vm.RecordBackspace();
                    e.Handled = false;
                    return;
                case Key.Enter when !inFind:
                    vm.RecordTyped("\n");
                    e.Handled = false;
                    return;
                default:
                    e.Handled = false;
                    return;
            }
        }
        catch (Exception ex) when (ex is FileSystemException or IOException or ArgumentException or UnauthorizedAccessException or InvalidOperationException)
        {
            vm.StatusText = ex.Message;
        }
    }

    private async Task SaveAsAsync(EditorViewModel vm)
    {
        if (vm.Current is not { } doc)
            return;
        var initial = doc.File?.DisplayPath ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) + Loc.T("/new.txt");
        var path = await Dialogs.PromptAsync(Loc.T("Save as"), Loc.T("Path:"), initial);
        if (string.IsNullOrWhiteSpace(path))
            return;
        var location = Location.LocalFromPath(Path.GetFullPath(path.Trim()));
        await vm.SaveAsAsync(new FileRef(location.Parent!, location.Name!.Value));
    }

    /// <summary>Reload in another encoding, or keep the text and change how it is saved (encoding, BOM, line ending).</summary>
    private async Task ChangeEncodingAsync(EditorViewModel vm)
    {
        if (vm.Current is not { } doc)
            return;
        var action = await Dialogs.ChooseAsync(Loc.T("Encoding and line endings"), Loc.F("Current: {0}", doc.Format.Describe()),
            [Loc.T("Reload with different encoding…"), Loc.T("Save with different encoding…"), Loc.T("Line endings: LF (Unix)"), Loc.T("Line endings: CRLF (Windows)"), Loc.T("Toggle BOM")]);
        var encodings = TextEncodings.Common;
        switch (action)
        {
            case 0 when await Dialogs.ChooseAsync(Loc.T("Reload"), Loc.T("Encoding:"), encodings) is { } i:
                await vm.ReloadWithEncodingAsync(encodings[i]);
                break;
            case 1 when await Dialogs.ChooseAsync(Loc.T("Save encoding"), Loc.T("Encoding:"), encodings) is { } i:
                vm.SetFormat(doc.Format with { Encoding = TextEncodings.Get(encodings[i]) });
                break;
            case 2:
                vm.SetFormat(doc.Format with { LineEnding = LineEnding.Lf });
                break;
            case 3:
                vm.SetFormat(doc.Format with { LineEnding = LineEnding.CrLf });
                break;
            case 4:
                vm.SetFormat(doc.Format with { Bom = !doc.Format.Bom });
                break;
        }
    }

    private void OnFindNext(object? sender, RoutedEventArgs e) => Vm?.FindNext();
    private void OnReplace(object? sender, RoutedEventArgs e) => Vm?.ReplaceNext();
    private void OnReplaceAll(object? sender, RoutedEventArgs e) => Vm?.ReplaceAll();
}
