using RavenCommander.Desktop.Services;
using C = RavenCommander.Desktop.Input.CommandIds;
using S = RavenCommander.Desktop.Services.RibbonItemSize;

namespace RavenCommander.Desktop.Input;

/// <summary>
/// U04: the built-in ribbon. Tab, group and label texts are English and translated when shown; a button without a
/// label shows the (translated) command title.
/// </summary>
public static class DefaultRibbon
{
    /// <summary>Commands of the application button (the File menu before the tabs).</summary>
    public static IReadOnlyList<string> ApplicationMenu { get; } =
    [
        C.Settings, C.KeyEditor, C.MenuEditor, "-", C.Palette, C.Help, "-", C.Quit,
    ];

    public static List<RibbonTabSpec> Create() =>
    [
        new("Home",
        [
            new("Clipboard",
            [
                new(C.ClipboardPaste, S.Large, "Paste"),
                new(C.ClipboardCopy, S.Medium, "Copy files"),
                new(C.ClipboardCut, S.Medium, "Cut files"),
                new(C.CopyNames, S.Medium, "Copy names"),
                new(C.CopyPaths, S.Medium, "Copy paths"),
                new(C.CopyDetails, S.Medium, "Copy details"),
            ]),
            new("Organize",
            [
                new(C.Copy, S.Large),
                new(C.Move, S.Large),
                new(C.Rename, S.Medium),
                new(C.Trash, S.Medium),
                new(C.Delete, S.Medium),
                new(C.SymbolicLink, S.Medium),
                new(C.HardLink, S.Medium),
                new(C.EditLink, S.Medium),
            ]),
            new("New",
            [
                new(C.MakeDirectory, S.Large),
                new(C.NewFile, S.Medium, "New file"),
            ]),
            new("Open",
            [
                new(C.View, S.Large, "View"),
                new(C.Edit, S.Large),
                new(C.OpenWith, S.Medium),
                new(C.HexEdit, S.Medium),
                new(C.Properties, S.Medium),
                new(C.Comment, S.Medium),
            ]),
            new("Mark",
            [
                new(C.SelectAll, S.Medium),
                new(C.MarkAndMeasure, S.Medium),
                new(C.UnselectAll, S.Medium),
                new(C.InvertSelection, S.Medium),
                new(C.SelectMask, S.Medium),
                new(C.UnselectMask, S.Medium),
                new(C.SelectSameExtension, S.Medium),
                new(C.RestoreSelection, S.Small),
                new(C.SelectionSave, S.Small),
                new(C.SelectionLoad, S.Small),
                new(C.SelectionFromClipboard, S.Small),
                new(C.SelectionFromOther, S.Small),
            ]),
        ]),
        new("View",
        [
            new("Panels",
            [
                new(C.SwapPanels, S.Large),
                new(C.LayoutSingle, S.Medium, "Single panel"),
                new(C.LayoutStacked, S.Medium, "Stacked"),
                new(C.LayoutEqual, S.Medium, "Equal sizes"),
                new(C.LinkedNavigation, S.Medium),
            ]),
            new("Layout",
            [
                new(C.ViewBrief, S.Large, "Brief"),
                new(C.ViewFull, S.Large, "Full"),
                new(C.ViewThumbnails, S.Large, "Thumbnails"),
                new(C.ViewColumns, S.Medium),
                new(C.BranchView, S.Medium, "Branch view"),
            ]),
            new("Other panel",
            [
                new(C.QuickView, S.Medium, "Quick view"),
                new(C.InfoPanel, S.Medium),
                new(C.TreePanel, S.Medium, "Directory tree"),
            ]),
            new("Sort",
            [
                new(C.SortByName, S.Medium, "Name"),
                new(C.SortByExtension, S.Medium, "Extension"),
                new(C.SortByModified, S.Medium, "Date"),
                new(C.SortBySize, S.Medium, "Size"),
                new(C.SortUnsorted, S.Medium),
                new(C.SortNatural, S.Medium),
                new(C.SortThenBy, S.Small),
                new(C.SortByField, S.Small),
            ]),
            new("Show",
            [
                new(C.ToggleHidden, S.Large),
                new(C.ToggleFileIcons, S.Medium),
                new(C.ViewFilter, S.Medium, "Filter…"),
                new(C.ViewAll, S.Medium, "All files"),
                new(C.QuickFilterMode, S.Medium, "Typing mode"),
            ]),
            new("Tabs",
            [
                new(C.TabNew, S.Medium),
                new(C.TabClose, S.Medium),
                new(C.TabReopen, S.Medium),
                new(C.TabLock, S.Medium),
                new(C.TabRename, S.Small),
                new(C.TabSetSave, S.Small),
                new(C.TabSetLoad, S.Small),
            ]),
            new("Navigation",
            [
                new(C.TabOpenCursor, S.Medium),
                new(C.TabPrevious, S.Medium),
                new(C.TabNext, S.Medium),
            ]),
            new("Zoom",
            [
                new(C.ZoomIn, S.Small),
                new(C.ZoomOut, S.Small),
                new(C.ZoomReset, S.Small),
            ]),
        ]),
        new("Tools",
        [
            new("Find",
            [
                new(C.Search, S.Large),
                new(C.CompareDirectories, S.Medium),
                new(C.CompareFiles, S.Medium),
            ]),
            new("Files",
            [
                new(C.MultiRename, S.Large),
                new(C.Tools, S.Large, "File tools…"),
                new(C.TrashBrowse, S.Medium),
            ]),
            new("Places",
            [
                new(C.Hotlist, S.Medium, "Hotlist"),
                new(C.HistoryList, S.Medium, "History"),
                new(C.DirectoryTree, S.Medium),
                new(C.VolumeLeft, S.Medium),
                new(C.VolumeRight, S.Medium),
            ]),
            new("Shell",
            [
                new(C.TerminalToggle, S.Large, "Terminal"),
                new(C.UserMenu, S.Medium),
                new(C.CommandLineFocus, S.Medium),
                new(C.InsertName, S.Medium),
                new(C.InsertPath, S.Medium),
            ]),
        ]),
        new("Archives",
        [
            new("Archive",
            [
                new(C.Pack, S.Large),
                new(C.Unpack, S.Large),
                new(C.TestArchive, S.Medium),
                new(C.EnterArchive, S.Medium),
            ]),
        ]),
        new("Network",
        [
            new("Connections",
            [
                new(C.Connections, S.Large),
                new(C.Sync, S.Large),
                new(C.SpeedLimit, S.Medium),
            ]),
        ]),
    ];
}
