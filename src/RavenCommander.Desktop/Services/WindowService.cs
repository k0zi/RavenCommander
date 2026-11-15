using Avalonia.Controls;
using RavenCommander.Desktop.ViewModels;
using RavenCommander.Desktop.Views;

namespace RavenCommander.Desktop.Services;

/// <summary>Opens the tool windows next to the main window; the editor is one window for every document.</summary>
public sealed class WindowService(Window owner) : IWindowService
{
    private EditorWindow? _editor;

    public void ShowSearch(SearchViewModel search) => new SearchWindow { DataContext = search }.Show(owner);

    public void ShowViewer(ViewerViewModel viewer) => new ViewerWindow { DataContext = viewer }.Show(owner);

    public void ShowEditor(EditorViewModel editor)
    {
        if (_editor is { IsVisible: true })
        {
            _editor.Activate();
            return;
        }
        _editor = new EditorWindow { DataContext = editor };
        _editor.Closed += (_, _) =>
        {
            _editor = null;
            editor.Documents.Clear(); // a closed window forgets its (saved or discarded) documents
            editor.Current = null;
        };
        _editor.Show(owner);
    }

    public void ShowDiff(DiffViewModel diff) => new DiffWindow { DataContext = diff }.Show(owner);

    public void ShowMultiRename(MultiRenameViewModel rename) => new MultiRenameWindow { DataContext = rename }.Show(owner);

    public void ShowSync(SyncViewModel sync) => new SyncWindow { DataContext = sync }.Show(owner);

    public void ShowHexEditor(HexEditorViewModel hex) => new HexEditorWindow { DataContext = hex }.Show(owner);

    private HelpWindow? _help;

    public void ShowHelp(string topic)
    {
        if (_help is not { IsVisible: true })
        {
            _help = new HelpWindow();
            _help.Closed += (_, _) => _help = null;
            _help.Show(owner);
        }
        _help.Activate();
        _help.ScrollTo(topic);
    }
}
