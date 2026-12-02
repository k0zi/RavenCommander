using RavenCommander.Core.Commands;

namespace RavenCommander.Desktop.Input;

/// <summary>M0 base profile, shared by the future TC and MC profiles (U01).</summary>
public static class DefaultKeyMap
{
    public const string PanelContext = "panel";

    /// <summary>M4 keys shared by every profile (terminal, command line, palette, help, zoom…).</summary>
    public static IEnumerable<KeyBinding> Extras(string profile)
    {
        yield return new("Ctrl+O", CommandIds.TerminalToggle);
        yield return new("Alt+X", CommandIds.Palette);
        yield return new("Ctrl+Enter", CommandIds.InsertName, PanelContext);
        yield return new("Ctrl+Shift+Enter", CommandIds.InsertPath, PanelContext);
        yield return new("Ctrl+Shift+M", CommandIds.UserMenu, PanelContext);
        yield return new("F1", CommandIds.Help);
        yield return new("Ctrl+Alt+K", CommandIds.KeyEditor);
        yield return new("Ctrl+OemPlus", CommandIds.ZoomIn);
        yield return new("Ctrl+OemMinus", CommandIds.ZoomOut);
        yield return new("Ctrl+0", CommandIds.ZoomReset);
        yield return new("Ctrl+Alt+L", CommandIds.LinkedNavigation);
        yield return new("Ctrl+Shift+F3", CommandIds.HexEdit, PanelContext);
        if (profile == KeyProfiles.TotalCommander)
            yield return new("Ctrl+Shift+Oem2", CommandIds.CommandLineFocus);
    }

    public static KeyMap Create() => new("common",
    [
        new("Tab", CommandIds.PanelSwitch),
        new("Shift+Tab", CommandIds.PanelSwitch),
        new("Enter", CommandIds.PanelOpen, PanelContext),
        new("Backspace", CommandIds.PanelParent, PanelContext),
        new("Ctrl+PageUp", CommandIds.PanelParent, PanelContext),
        new("Ctrl+Backslash", CommandIds.PanelRoot, PanelContext),
        new("Up", CommandIds.CursorUp, PanelContext),
        new("Down", CommandIds.CursorDown, PanelContext),
        new("PageUp", CommandIds.CursorPageUp, PanelContext),
        new("PageDown", CommandIds.CursorPageDown, PanelContext),
        new("Home", CommandIds.CursorHome, PanelContext),
        new("End", CommandIds.CursorEnd, PanelContext),
        new("Insert", CommandIds.ToggleMark, PanelContext),
        new("Ctrl+R", CommandIds.PanelReload),
        new("Ctrl+L", CommandIds.EditPath),
        new("Alt+F4", CommandIds.Quit),
        new("F10", CommandIds.Quit),
        // TC: F9 activates the menu; here the key tips of the ribbon
        new("F9", CommandIds.RibbonKeyTips),
        new("F5", CommandIds.Copy, PanelContext),
        new("F6", CommandIds.Move, PanelContext),
        new("Shift+F6", CommandIds.Rename, PanelContext),
        new("F2", CommandIds.Rename, PanelContext),
        new("F7", CommandIds.MakeDirectory, PanelContext),
        new("F8", CommandIds.Trash, PanelContext),
        new("Delete", CommandIds.Trash, PanelContext),
        new("Shift+F8", CommandIds.Delete, PanelContext),
        new("Shift+Delete", CommandIds.Delete, PanelContext),
        new("Ctrl+U", CommandIds.SwapPanels),
        new("Ctrl+Left", CommandIds.OpenInOther, PanelContext),
        new("Ctrl+Right", CommandIds.OpenInOther, PanelContext),
        new("Alt+Left", CommandIds.HistoryBack, PanelContext),
        new("Alt+Right", CommandIds.HistoryForward, PanelContext),
        new("Ctrl+H", CommandIds.ToggleHidden),
        new("Ctrl+F3", CommandIds.SortByName, PanelContext),
        new("Ctrl+F4", CommandIds.SortByExtension, PanelContext),
        new("Ctrl+F5", CommandIds.SortByModified, PanelContext),
        new("Ctrl+F6", CommandIds.SortBySize, PanelContext),
        new("Ctrl+F7", CommandIds.SortUnsorted, PanelContext),
        new("Ctrl+B", CommandIds.BranchView, PanelContext),
        new("Space", CommandIds.MarkAndMeasure, PanelContext),
        new("Add", CommandIds.SelectMask, PanelContext),
        new("Subtract", CommandIds.UnselectMask, PanelContext),
        new("Multiply", CommandIds.InvertSelection, PanelContext),
        new("Divide", CommandIds.RestoreSelection, PanelContext),
        new("Alt+Add", CommandIds.SelectSameExtension, PanelContext),
        new("Ctrl+A", CommandIds.SelectAll, PanelContext),
        new("Ctrl+Add", CommandIds.SelectAll, PanelContext),
        new("Ctrl+Subtract", CommandIds.UnselectAll, PanelContext),
        new("Ctrl+T", CommandIds.TabNew),
        new("Ctrl+Up", CommandIds.TabOpenCursor, PanelContext),
        new("Ctrl+W", CommandIds.TabClose),
        new("Ctrl+Tab", CommandIds.TabNext),
        new("Ctrl+Shift+Tab", CommandIds.TabPrevious),
        new("Ctrl+Shift+T", CommandIds.TabReopen),
        new("Ctrl+Shift+L", CommandIds.TabLock),
        new("Ctrl+Shift+R", CommandIds.TabRename),
        new("Ctrl+Shift+S", CommandIds.TabSetSave),
        new("Ctrl+Shift+O", CommandIds.TabSetLoad),
        new("Ctrl+Shift+H", CommandIds.LayoutStacked),
        new("Ctrl+Shift+P", CommandIds.LayoutSingle),
        new("Ctrl+Shift+E", CommandIds.LayoutEqual),
        new("Ctrl+D", CommandIds.Hotlist),
        new("Alt+F1", CommandIds.VolumeLeft),
        new("Alt+F2", CommandIds.VolumeRight),
        new("Alt+Down", CommandIds.HistoryList, PanelContext),
        new("Ctrl+Shift+F", CommandIds.QuickFilterMode),
        new("Alt+Enter", CommandIds.Properties, PanelContext),
        new("Ctrl+Shift+F5", CommandIds.SymbolicLink, PanelContext),
        new("Ctrl+Shift+F7", CommandIds.HardLink, PanelContext),
        new("Ctrl+Shift+F6", CommandIds.EditLink, PanelContext),
        new("Ctrl+Q", CommandIds.QuickView),
        new("Ctrl+Shift+I", CommandIds.InfoPanel),
        new("Alt+F10", CommandIds.DirectoryTree, PanelContext),
        new("Ctrl+F12", CommandIds.ViewFilter, PanelContext),
        new("Ctrl+F10", CommandIds.ViewAll, PanelContext),
        new("Ctrl+Shift+B", CommandIds.SpeedLimit),
        new("Ctrl+Shift+K", CommandIds.TrashBrowse),
        new("Ctrl+Shift+Add", CommandIds.SelectionLoad, PanelContext),
        new("Ctrl+Shift+Subtract", CommandIds.SelectionSave, PanelContext),
        new("Ctrl+F8", CommandIds.TreePanel),
        new("Ctrl+PageDown", CommandIds.EnterArchive, PanelContext),
        new("Alt+F5", CommandIds.Pack, PanelContext),
        new("Alt+F9", CommandIds.Unpack, PanelContext),
        new("Alt+Shift+F9", CommandIds.TestArchive, PanelContext),
        new("Ctrl+F", CommandIds.Connections),
        new("Ctrl+Shift+Y", CommandIds.Sync),
        new("F3", CommandIds.View, PanelContext),
        new("F4", CommandIds.Edit, PanelContext),
        new("Shift+F4", CommandIds.NewFile, PanelContext),
        new("Alt+F7", CommandIds.Search),
        new("Shift+F2", CommandIds.CompareDirectories),
        new("Ctrl+Shift+D", CommandIds.CompareFiles),
        new("Ctrl+M", CommandIds.MultiRename, PanelContext),
        new("Ctrl+Shift+U", CommandIds.Tools, PanelContext),
        new("Ctrl+C", CommandIds.ClipboardCopy, PanelContext),
        new("Ctrl+X", CommandIds.ClipboardCut, PanelContext),
        new("Ctrl+V", CommandIds.ClipboardPaste, PanelContext),
        new("Alt+Shift+N", CommandIds.CopyNames, PanelContext),
        new("Alt+Shift+P", CommandIds.CopyPaths, PanelContext),
        new("Alt+Shift+D", CommandIds.CopyDetails, PanelContext),
        new("Ctrl+Z", CommandIds.Comment, PanelContext),
        new("Shift+F10", CommandIds.OpenWith, PanelContext),
        new("Ctrl+F1", CommandIds.ViewBrief, PanelContext),
        new("Ctrl+F2", CommandIds.ViewFull, PanelContext),
        new("Ctrl+Shift+F1", CommandIds.ViewThumbnails, PanelContext),
        new("Ctrl+Shift+F2", CommandIds.ViewColumns, PanelContext),
        new("Left", CommandIds.CursorColumnLeft, PanelContext),
        new("Right", CommandIds.CursorColumnRight, PanelContext),
        // TC: Shift + cursor keys mark the items the cursor passes
        new("Shift+Up", CommandIds.MarkUp, PanelContext),
        new("Shift+Down", CommandIds.MarkDown, PanelContext),
        new("Shift+PageUp", CommandIds.MarkPageUp, PanelContext),
        new("Shift+PageDown", CommandIds.MarkPageDown, PanelContext),
        new("Shift+Home", CommandIds.MarkHome, PanelContext),
        new("Shift+End", CommandIds.MarkEnd, PanelContext),
        new("Shift+Left", CommandIds.MarkColumnLeft, PanelContext),
        new("Shift+Right", CommandIds.MarkColumnRight, PanelContext),
    ]);
}

public static class CommandIds
{
    public const string PanelSwitch = "panel.switch";
    public const string PanelOpen = "panel.open";
    public const string PanelParent = "panel.parent";
    public const string PanelRoot = "panel.root";
    public const string PanelReload = "panel.reload";
    public const string CursorUp = "panel.cursorUp";
    public const string CursorDown = "panel.cursorDown";
    public const string CursorPageUp = "panel.cursorPageUp";
    public const string CursorPageDown = "panel.cursorPageDown";
    public const string CursorHome = "panel.cursorHome";
    public const string CursorEnd = "panel.cursorEnd";
    public const string ToggleMark = "panel.toggleMark";
    public const string EditPath = "panel.editPath";
    public const string Quit = "app.quit";
    public const string Copy = "file.copy";
    public const string Move = "file.move";
    public const string Rename = "file.rename";
    public const string MakeDirectory = "file.mkdir";
    public const string Trash = "file.trash";
    public const string Delete = "file.delete";
    public const string SwapPanels = "panel.swap";
    public const string OpenInOther = "panel.openInOther";
    public const string HistoryBack = "panel.back";
    public const string HistoryForward = "panel.forward";
    public const string ToggleHidden = "panel.toggleHidden";
    public const string ToggleFileIcons = "panel.toggleIcons";
    public const string SortByName = "panel.sortName";
    public const string SortByExtension = "panel.sortExtension";
    public const string SortByModified = "panel.sortModified";
    public const string SortBySize = "panel.sortSize";
    public const string SortUnsorted = "panel.sortUnsorted";
    public const string SortThenBy = "panel.sortThenBy";
    public const string BranchView = "panel.branchView";
    public const string SortByField = "panel.sortField";
    public const string SortNatural = "panel.sortNatural";
    public const string MarkAndMeasure = "select.markAndMeasure";
    public const string SelectMask = "select.mask";
    public const string UnselectMask = "select.unmask";
    public const string InvertSelection = "select.invert";
    public const string SelectAll = "select.all";
    public const string UnselectAll = "select.none";
    public const string RestoreSelection = "select.restore";
    public const string SelectSameExtension = "select.sameExtension";
    public const string SelectionFromOther = "select.fromOther";
    public const string TabNew = "tab.new";
    public const string TabOpenCursor = "tab.openCursor";
    public const string TabClose = "tab.close";
    public const string TabNext = "tab.next";
    public const string TabPrevious = "tab.previous";
    public const string TabReopen = "tab.reopen";
    public const string TabLock = "tab.lock";
    public const string TabRename = "tab.rename";
    public const string TabSetSave = "tab.saveSet";
    public const string TabSetLoad = "tab.loadSet";
    public const string LayoutStacked = "layout.stacked";
    public const string LayoutSingle = "layout.single";
    public const string LayoutEqual = "layout.equal";
    public const string Hotlist = "places.hotlist";
    public const string VolumeLeft = "places.volumeLeft";
    public const string VolumeRight = "places.volumeRight";
    public const string HistoryList = "places.history";
    public const string QuickFilterMode = "panel.quickFilterMode";
    public const string Properties = "file.properties";
    public const string SymbolicLink = "file.symlink";
    public const string HardLink = "file.hardlink";
    public const string EditLink = "file.editLink";
    public const string QuickView = "view.quick";
    public const string InfoPanel = "view.info";
    public const string DirectoryTree = "places.tree";
    public const string ViewFilter = "view.filter";
    public const string ViewAll = "view.all";
    public const string SpeedLimit = "jobs.speedLimit";
    public const string TrashBrowse = "file.trashBrowse";
    public const string ViewBrief = "view.brief";
    public const string ViewThumbnails = "view.thumbnails";
    public const string TerminalToggle = "shell.terminal";
    public const string CommandLineFocus = "shell.commandLine";
    public const string Palette = "app.palette";
    public const string InsertName = "shell.insertName";
    public const string InsertPath = "shell.insertPath";
    public const string UserMenu = "shell.userMenu";
    public const string Help = "app.help";
    public const string KeyEditor = "app.keys";
    public const string MenuEditor = "app.editMenu";
    public const string RibbonKeyTips = "app.ribbonKeys";
    public const string ZoomIn = "view.zoomIn";
    public const string ZoomOut = "view.zoomOut";
    public const string ZoomReset = "view.zoomReset";
    public const string LinkedNavigation = "panel.linked";
    public const string HexEdit = "file.hexEdit";
    public const string Settings = "app.settings";
    public const string EnterArchive = "archive.enter";
    public const string Pack = "archive.pack";
    public const string Unpack = "archive.unpack";
    public const string TestArchive = "archive.test";
    public const string Connections = "net.connections";
    public const string Sync = "sync.directories";
    public const string View = "file.view";
    public const string Edit = "file.edit";
    public const string NewFile = "file.new";
    public const string Search = "search.files";
    public const string CompareDirectories = "search.compareDirectories";
    public const string CompareFiles = "search.compareFiles";
    public const string MultiRename = "file.multiRename";
    public const string Tools = "file.tools";
    public const string ClipboardCopy = "clipboard.copy";
    public const string ClipboardCut = "clipboard.cut";
    public const string ClipboardPaste = "clipboard.paste";
    public const string CopyNames = "clipboard.names";
    public const string CopyPaths = "clipboard.paths";
    public const string CopyDetails = "clipboard.details";
    public const string Comment = "file.comment";
    public const string OpenWith = "file.openWith";
    public const string TreePanel = "view.tree";
    public const string SelectionSave = "select.save";
    public const string SelectionLoad = "select.load";
    public const string SelectionFromClipboard = "select.fromClipboard";
    public const string ViewFull = "view.full";
    public const string ViewColumns = "view.columns";
    public const string CursorColumnLeft = "panel.columnLeft";
    public const string CursorColumnRight = "panel.columnRight";
    public const string MarkUp = "panel.markUp";
    public const string MarkDown = "panel.markDown";
    public const string MarkPageUp = "panel.markPageUp";
    public const string MarkPageDown = "panel.markPageDown";
    public const string MarkHome = "panel.markHome";
    public const string MarkEnd = "panel.markEnd";
    public const string MarkColumnLeft = "panel.markColumnLeft";
    public const string MarkColumnRight = "panel.markColumnRight";
}
