using RavenCommander.Core.Locations;
using RavenCommander.Desktop.ViewModels;

namespace RavenCommander.Desktop.Services;

/// <summary>Opens the tool windows (viewer, editor, search, diff, rename). Tests record the view models instead.</summary>
public interface IWindowService
{
    void ShowSearch(SearchViewModel search);
    void ShowViewer(ViewerViewModel viewer);
    /// <summary>Shows (or raises) the one editor window of <see cref="MainViewModel.Editor"/>.</summary>
    void ShowEditor(EditorViewModel editor);
    void ShowDiff(DiffViewModel diff);
    void ShowMultiRename(MultiRenameViewModel rename);
    void ShowSync(SyncViewModel sync);
    void ShowHexEditor(HexEditorViewModel hex);
    /// <summary>The help, scrolled to a section (its heading anchor).</summary>
    void ShowHelp(string topic);
}

/// <summary>F09: the system clipboard: file lists (copy/cut) and text.</summary>
public interface IClipboardService
{
    Task SetFilesAsync(IReadOnlyList<Location> files, bool cut);
    /// <summary>Files on the clipboard (from us or another file manager), or none.</summary>
    Task<(IReadOnlyList<Location> Files, bool Cut)> GetFilesAsync();
    Task SetTextAsync(string text);
    Task<string?> GetTextAsync();
}
