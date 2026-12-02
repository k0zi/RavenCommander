using RavenCommander.Core.Localization;
using RavenCommander.Core.Commands;
using RavenCommander.Core.Panels;
using RavenCommander.Core.Providers;
using RavenCommander.Desktop.ViewModels;

namespace RavenCommander.Desktop.Input;

/// <summary>Registers the built-in commands. Every entry point (keys, menus, CLI) runs these by id.</summary>
public static class AppCommands
{
    public static void Register(CommandRegistry registry)
    {
        Add(registry, CommandIds.PanelSwitch, "Switch panel", vm => vm.SwitchPanel(), "P01");
        Add(registry, CommandIds.PanelOpen, "Open", vm => vm.OpenCurrentAsync(), "P02", "F01");
        Add(registry, CommandIds.PanelParent, "Parent directory", vm => vm.Active.Model.NavigateUpAsync(), "P02");
        Add(registry, CommandIds.PanelRoot, "Root directory", vm =>
        {
            var l = vm.Active.Location;
            while (l.Parent is { } p)
                l = p;
            return vm.Active.NavigateAsync(l);
        }, "P02");
        // a manual refresh also drops the remembered listing of a remote directory
        Add(registry, CommandIds.PanelReload, "Reread", vm =>
        {
            if (vm.Providers.Get(vm.Active.Location) is ICachingProvider cache)
                cache.Invalidate(vm.Active.Location);
            return vm.Active.Model.ReloadAsync();
        }, "P08");
        // in the thumbnail view Up/Down move a row of tiles
        Add(registry, CommandIds.CursorUp, "Cursor up", vm => vm.Active.Model.MoveCursor(vm.Active.IsThumbnails ? -vm.Active.TilesPerRow : -1), "P07");
        Add(registry, CommandIds.CursorDown, "Cursor down", vm => vm.Active.Model.MoveCursor(vm.Active.IsThumbnails ? vm.Active.TilesPerRow : 1), "P07");
        Add(registry, CommandIds.CursorPageUp, "Page up", vm => vm.Active.Model.MoveCursor(-Math.Max(1, vm.Active.PageSize - 1)), "P07");
        Add(registry, CommandIds.CursorPageDown, "Page down", vm => vm.Active.Model.MoveCursor(Math.Max(1, vm.Active.PageSize - 1)), "P07");
        Add(registry, CommandIds.CursorHome, "Top of list", vm => vm.Active.Model.SetCursor(0), "P07");
        Add(registry, CommandIds.CursorEnd, "End of list", vm => vm.Active.Model.SetCursor(int.MaxValue), "P07");
        Add(registry, CommandIds.ToggleMark, "Toggle mark", vm => vm.Active.Model.ToggleSelectionAndAdvance(), "P07");
        Add(registry, CommandIds.EditPath, "Edit path", vm => vm.RequestEditPath(), "P02");
        Add(registry, CommandIds.Quit, "Quit", vm => vm.RequestClose(), "U01");

        // file operations (F01–F04)
        Add(registry, CommandIds.Copy, "Copy", vm => vm.CopyOrMoveAsync(move: false), "F01", "F02", "F03");
        Add(registry, CommandIds.Move, "Move", vm => vm.CopyOrMoveAsync(move: true), "F01", "F02", "F03");
        Add(registry, CommandIds.Rename, "Rename", vm => vm.RenameAsync(), "F01");
        Add(registry, CommandIds.MakeDirectory, "New directory", vm => vm.MakeDirectoryAsync(), "F01");
        Add(registry, CommandIds.Trash, "Move to trash", vm => vm.DeleteAsync(permanently: false), "F04");
        Add(registry, CommandIds.Delete, "Delete permanently", vm => vm.DeleteAsync(permanently: true), "F04");

        // panels (P01, P02, P05, P06)
        Add(registry, CommandIds.SwapPanels, "Swap panels", vm => vm.SwapPanelsAsync(), "P01");
        Add(registry, CommandIds.OpenInOther, "Open in other panel", vm => vm.OpenInOtherPanelAsync(), "P02");
        Add(registry, CommandIds.HistoryBack, "Back", vm => vm.Active.Model.GoBackAsync(), "P02");
        Add(registry, CommandIds.HistoryForward, "Forward", vm => vm.Active.Model.GoForwardAsync(), "P02");
        Add(registry, CommandIds.ToggleHidden, "Hidden files", vm => vm.ToggleHiddenAsync(), "P06");
        Add(registry, CommandIds.ToggleFileIcons, "File icons", vm => vm.ShowFileIcons = !vm.ShowFileIcons, "P04");
        Add(registry, CommandIds.SortByName, "Sort by name", vm => vm.Active.Model.SortBy(PanelSortKey.Name), "P05");
        Add(registry, CommandIds.SortByExtension, "Sort by extension", vm => vm.Active.Model.SortBy(PanelSortKey.Extension), "P05");
        Add(registry, CommandIds.SortByModified, "Sort by date", vm => vm.Active.Model.SortBy(PanelSortKey.Modified), "P05");
        Add(registry, CommandIds.SortBySize, "Sort by size", vm => vm.Active.Model.SortBy(PanelSortKey.Size), "P05");
        Add(registry, CommandIds.SortUnsorted, "Unsorted", vm => vm.Active.Model.SortBy(PanelSortKey.Unsorted), "P05");
        Add(registry, CommandIds.BranchView, "Branch view: all files from subdirectories too", vm => vm.ToggleBranchViewAsync(), "P04");
        Add(registry, CommandIds.SortThenBy, "Secondary sort key…", vm => vm.ChooseSecondarySortAsync(), "P05");
        Add(registry, CommandIds.SortByField, "Sort by plugin field…", vm => vm.SortByPluginFieldAsync(), "P05");
        Add(registry, CommandIds.SortNatural, "Natural sort", vm =>
            vm.Active.Model.SetSort(vm.Active.Model.Sort with { Natural = !vm.Active.Model.Sort.Natural }), "P05");

        // selection (P07, P08)
        Add(registry, CommandIds.MarkAndMeasure, "Mark and calculate size", vm => vm.MarkAndMeasureAsync(), "P07", "P08");
        Add(registry, CommandIds.SelectMask, "Mark by mask", vm => vm.SelectByMaskAsync(select: true), "P07");
        Add(registry, CommandIds.UnselectMask, "Unmark by mask", vm => vm.SelectByMaskAsync(select: false), "P07");
        Add(registry, CommandIds.InvertSelection, "Invert selection", vm => vm.Active.Model.InvertSelection(), "P07");
        Add(registry, CommandIds.SelectAll, "Mark all", vm => vm.Active.Model.SelectAll(), "P07");
        Add(registry, CommandIds.UnselectAll, "Unmark all", vm => vm.Active.Model.ClearSelection(), "P07");
        Add(registry, CommandIds.RestoreSelection, "Restore selection", vm => vm.Active.Model.RestoreSelection(), "P07");
        Add(registry, CommandIds.SelectSameExtension, "Mark same extension", vm => vm.Active.Model.SelectSameExtension(), "P07");
        // tabs (P03)
        Add(registry, CommandIds.TabNew, "New tab", vm => vm.NewTabAsync(), "P03");
        Add(registry, CommandIds.TabOpenCursor, "Open directory in new tab", vm => vm.OpenCursorInNewTabAsync(), "P03");
        Add(registry, CommandIds.TabClose, "Close tab", vm => vm.CloseTab(), "P03");
        Add(registry, CommandIds.TabNext, "Next tab", vm => vm.ActiveSide.SelectRelative(1), "P03");
        Add(registry, CommandIds.TabPrevious, "Previous tab", vm => vm.ActiveSide.SelectRelative(-1), "P03");
        Add(registry, CommandIds.TabReopen, "Reopen closed tab", vm => vm.ActiveSide.ReopenClosedAsync(), "P03");
        Add(registry, CommandIds.TabLock, "Lock tab", vm => vm.CycleTabLock(), "P03");
        Add(registry, CommandIds.TabRename, "Rename tab", vm => vm.RenameTabAsync(), "P03");
        Add(registry, CommandIds.TabSetSave, "Save tab group", vm => vm.SaveTabSetAsync(), "P03");
        Add(registry, CommandIds.TabSetLoad, "Load tab group", vm => vm.LoadTabSetAsync(), "P03");

        // layout and places (P01, P02, P08)
        Add(registry, CommandIds.LayoutStacked, "Panels stacked / side by side", vm => vm.IsStacked = !vm.IsStacked, "P01");
        Add(registry, CommandIds.LayoutSingle, "Single-panel view", vm => vm.IsSinglePanel = !vm.IsSinglePanel, "P01");
        Add(registry, CommandIds.LayoutEqual, "Equal panel sizes", vm => vm.RequestEqualize(), "P01");
        Add(registry, CommandIds.Hotlist, "Directory hotlist", vm => vm.ShowHotlistAsync(), "P08");
        Add(registry, CommandIds.VolumeLeft, "Volume in left panel", vm => vm.ChooseVolumeAsync(left: true), "P02");
        Add(registry, CommandIds.VolumeRight, "Volume in right panel", vm => vm.ChooseVolumeAsync(left: false), "P02");
        Add(registry, CommandIds.HistoryList, "Directory history", vm => vm.ShowHistoryAsync(), "P02", "P08");
        Add(registry, CommandIds.QuickFilterMode, "Typing: jump / filter / command line", vm => vm.ToggleQuickFilterMode(), "P06");

        // properties and links (F05, F06)
        Add(registry, CommandIds.Properties, "Properties", vm => vm.ShowPropertiesAsync(), "F05");
        Add(registry, CommandIds.SymbolicLink, "Symbolic link", vm => vm.MakeLinkAsync(hard: false), "F06");
        Add(registry, CommandIds.HardLink, "Hard link", vm => vm.MakeLinkAsync(hard: true), "F06");
        Add(registry, CommandIds.EditLink, "Link target", vm => vm.EditLinkAsync(), "F06");

        // preview, tree, view filter, jobs, trash (P02, P04, P06, F03, F04)
        Add(registry, CommandIds.QuickView, "Quick view in other panel", vm => vm.TogglePreview(PreviewMode.QuickView), "P04");
        Add(registry, CommandIds.InfoPanel, "Info panel", vm => vm.TogglePreview(PreviewMode.Info), "P04");
        Add(registry, CommandIds.TreePanel, "Directory tree panel", vm => vm.ToggleTree(), "P04");
        Add(registry, CommandIds.DirectoryTree, "Directory tree", vm => vm.ShowDirectoryTreeAsync(), "P02");
        Add(registry, CommandIds.ViewFilter, "View filter", vm => vm.ChooseViewFilterAsync(), "P06");
        Add(registry, CommandIds.ViewAll, "Show all files", vm => vm.ClearViewFilter(), "P06");
        Add(registry, CommandIds.SpeedLimit, "Copy speed limit", vm => vm.SetSpeedLimitAsync(), "F03");
        Add(registry, CommandIds.TrashBrowse, "Trash", vm => vm.ShowTrashAsync(), "F04");

        Add(registry, CommandIds.SelectionSave, "Save selection", vm => vm.SaveSelectionAsync(), "P07");
        Add(registry, CommandIds.SelectionLoad, "Load selection", vm => vm.LoadSelectionAsync(), "P07");
        Add(registry, CommandIds.SelectionFromClipboard, "Mark from clipboard", vm => vm.SelectFromClipboardAsync(), "P07");

        // view modes and columns (P04)
        Add(registry, CommandIds.ViewBrief, "Brief view", vm => vm.Active.IsBrief = true, "P04");
        Add(registry, CommandIds.ViewFull, "Full view", vm => vm.Active.IsBrief = vm.Active.IsThumbnails = false, "P04");
        Add(registry, CommandIds.ViewThumbnails, "Thumbnail view", vm => vm.Active.IsThumbnails = true, "P04");
        Add(registry, CommandIds.ViewColumns, "Columns", vm => vm.ChooseColumnsAsync(), "P04");
        // in the brief view Left/Right move a column; in the detailed view they are not used
        // (in the thumbnail view they step one tile)
        Add(registry, CommandIds.CursorColumnLeft, "Previous column", vm => vm.Active.Model.MoveCursor(vm.Active.IsThumbnails ? -1 : -vm.Active.PageSize), "P04",
            canExecute: vm => vm.Active.IsBrief || vm.Active.IsThumbnails);
        Add(registry, CommandIds.CursorColumnRight, "Next column", vm => vm.Active.Model.MoveCursor(vm.Active.IsThumbnails ? 1 : vm.Active.PageSize), "P04",
            canExecute: vm => vm.Active.IsBrief || vm.Active.IsThumbnails);
        // TC: Shift + cursor keys mark (or unmark, by the first item) what the cursor passes
        Add(registry, CommandIds.MarkUp, "Mark and move up", vm => vm.Active.Model.MarkAndMove(vm.Active.IsThumbnails ? -vm.Active.TilesPerRow : -1), "P07");
        Add(registry, CommandIds.MarkDown, "Mark and move down", vm => vm.Active.Model.MarkAndMove(vm.Active.IsThumbnails ? vm.Active.TilesPerRow : 1), "P07");
        Add(registry, CommandIds.MarkPageUp, "Mark a page up", vm => vm.Active.Model.MarkAndMove(-Math.Max(1, vm.Active.PageSize - 1)), "P07");
        Add(registry, CommandIds.MarkPageDown, "Mark a page down", vm => vm.Active.Model.MarkAndMove(Math.Max(1, vm.Active.PageSize - 1)), "P07");
        Add(registry, CommandIds.MarkHome, "Mark to the top", vm => vm.Active.Model.MarkTo(0), "P07");
        Add(registry, CommandIds.MarkEnd, "Mark to the end", vm => vm.Active.Model.MarkTo(int.MaxValue), "P07");
        Add(registry, CommandIds.MarkColumnLeft, "Mark the previous column", vm => vm.Active.Model.MarkAndMove(vm.Active.IsThumbnails ? -1 : -vm.Active.PageSize), "P07",
            canExecute: vm => vm.Active.IsBrief || vm.Active.IsThumbnails);
        Add(registry, CommandIds.MarkColumnRight, "Mark the next column", vm => vm.Active.Model.MarkAndMove(vm.Active.IsThumbnails ? 1 : vm.Active.PageSize), "P07",
            canExecute: vm => vm.Active.IsBrief || vm.Active.IsThumbnails);

        // M2: viewer, editor, search, compare, tools (V01–V04, S01–S05, P10, F07–F10)
        Add(registry, CommandIds.View, "Viewer", vm => vm.ViewAsync(), "V01", "V02");
        Add(registry, CommandIds.Edit, "Edit", vm => vm.EditAsync(), "V03", "V04");
        Add(registry, CommandIds.NewFile, "Edit new file", vm => vm.NewFileAsync(), "V03");
        Add(registry, CommandIds.Search, "Search", vm => vm.ShowSearch(), "S01", "S02", "S03", "P10");
        Add(registry, CommandIds.CompareDirectories, "Compare directories", vm => vm.CompareDirectoriesAsync(), "S04");
        Add(registry, CommandIds.CompareFiles, "Compare files", vm => vm.CompareFilesAsync(), "S05");
        Add(registry, CommandIds.MultiRename, "Multi-rename", vm => vm.MultiRenameAsync(), "F07");
        Add(registry, CommandIds.Tools, "Tools", vm => vm.ShowToolsAsync(), "F08", "F09", "P10");
        Add(registry, CommandIds.ClipboardCopy, "Copy files to clipboard", vm => vm.CopyFilesToClipboardAsync(cut: false), "F09");
        Add(registry, CommandIds.ClipboardCut, "Cut files", vm => vm.CopyFilesToClipboardAsync(cut: true), "F09");
        Add(registry, CommandIds.ClipboardPaste, "Paste files", vm => vm.PasteFilesAsync(), "F09");
        Add(registry, CommandIds.CopyNames, "Copy names to clipboard", vm => vm.CopyNamesAsync(Core.Tools.ListFormat.Names), "F09");
        Add(registry, CommandIds.CopyPaths, "Copy paths to clipboard", vm => vm.CopyNamesAsync(Core.Tools.ListFormat.FullPaths), "F09");
        Add(registry, CommandIds.CopyDetails, "Copy details to clipboard", vm => vm.CopyNamesAsync(Core.Tools.ListFormat.Details), "F09");
        Add(registry, CommandIds.Comment, "Comment", vm => vm.EditCommentAsync(), "F09");
        Add(registry, CommandIds.OpenWith, "Open with", vm => vm.OpenWithAsync(), "F10");

        // M3: archives, connections, synchronisation (A01–A03, N01–N03, S06)
        Add(registry, CommandIds.EnterArchive, "Enter archive", vm => vm.EnterArchiveAsync(), "A01");
        Add(registry, CommandIds.Pack, "Pack", vm => vm.PackAsync(), "A02");
        Add(registry, CommandIds.Unpack, "Unpack", vm => vm.UnpackAsync(), "A01", "A03");
        Add(registry, CommandIds.TestArchive, "Test archive", vm => vm.TestArchiveAsync(), "A02");
        Add(registry, CommandIds.Connections, "Connections", vm => vm.ShowConnectionsAsync(), "N01", "N02", "N03");
        Add(registry, CommandIds.Sync, "Synchronize", vm => vm.ShowSync(), "S06");

        // M4: command line, terminal, palette, keys, help, zoom, linked panels (U01–U06, P09, V05)
        Add(registry, CommandIds.TerminalToggle, "Toggle terminal", vm => vm.ToggleTerminal(), "U03");
        Add(registry, CommandIds.CommandLineFocus, "Command line", vm => vm.FocusCommandLine(), "U02");
        Add(registry, CommandIds.InsertName, "Name to command line", vm => vm.InsertIntoCommandLine(fullPath: false), "U02");
        Add(registry, CommandIds.InsertPath, "Path to command line", vm => vm.InsertIntoCommandLine(fullPath: true), "U02");
        Add(registry, CommandIds.Palette, "Commands", vm => vm.ShowPalette(), "U02");
        Add(registry, CommandIds.UserMenu, "User menu", vm => vm.ShowUserMenuAsync(), "U03");
        Add(registry, CommandIds.Help, "Help", vm => vm.ShowHelp(), "U04");
        Add(registry, CommandIds.KeyEditor, "Keys", vm => vm.EditKeysAsync(), "U01");
        Add(registry, CommandIds.MenuEditor, "Edit ribbon…", vm => vm.EditRibbonAsync(), "U04");
        Add(registry, CommandIds.RibbonKeyTips, "Ribbon key tips", vm =>
        {
            vm.ShowRibbonKeyTips();
            return Task.CompletedTask;
        }, "U04");
        Add(registry, CommandIds.ZoomIn, "Zoom in", vm => vm.Zoom += 0.1, "U06");
        Add(registry, CommandIds.ZoomOut, "Zoom out", vm => vm.Zoom -= 0.1, "U06");
        Add(registry, CommandIds.ZoomReset, "Actual size", vm => vm.Zoom = 1, "U06");
        Add(registry, CommandIds.LinkedNavigation, "Linked navigation", vm => vm.ToggleLinkedNavigation(), "P09");
        Add(registry, CommandIds.HexEdit, "Hex edit", vm => vm.HexEditAsync(), "V05");
        Add(registry, CommandIds.Settings, "Settings", vm => vm.ShowSettingsAsync(), "U04", "U05");

        Add(registry, CommandIds.SelectionFromOther, "Take over selection from the other panel", vm =>
            vm.Active.Model.Select(vm.Passive.Model.Selection), "P07");
    }

    private static void Add(CommandRegistry registry, string id, string title, Action<MainViewModel> action, params string[] requirements) =>
        Add(registry, id, title, vm =>
        {
            action(vm);
            return Task.CompletedTask;
        }, requirements);

    private static void Add(CommandRegistry registry, string id, string title, Action<MainViewModel> action, string requirement,
        Func<MainViewModel, bool> canExecute) =>
        registry.Register(new CommandDefinition(
            id,
            title,
            (ctx, _, _) =>
            {
                action((MainViewModel)ctx);
                return Task.CompletedTask;
            },
            ctx => ctx is MainViewModel vm && canExecute(vm),
            requirements: [requirement]));

    private static void Add(CommandRegistry registry, string id, string title, Func<MainViewModel, Task> action, params string[] requirements) =>
        registry.Register(new CommandDefinition(
            id,
            title,
            (ctx, _, _) => action((MainViewModel)ctx),
            ctx => ctx is MainViewModel,
            requirements: requirements));
}
