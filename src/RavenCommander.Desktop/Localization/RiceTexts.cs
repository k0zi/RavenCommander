using KD.Avalonia.Rice;
using RavenCommander.Core.Localization;

namespace RavenCommander.Desktop.Localization;

/// <summary>U04: the texts of the Rice controls the program uses, in the chosen language.</summary>
internal static class RiceTexts
{
    public static void Apply()
    {
        RiceStrings.ThemeSettings = Loc.T("Theme settings");
        RiceStrings.Theme = Loc.T("Theme");
        RiceStrings.About = Loc.T("About");
        RiceStrings.Minimize = Loc.T("Minimize");
        RiceStrings.Maximize = Loc.T("Maximize");
        RiceStrings.Restore = Loc.T("Restore");
        RiceStrings.Close = Loc.T("Close");
        RiceStrings.Author = Loc.T("Author");
        RiceStrings.Version = Loc.T("Version");
        RiceStrings.Ok = Loc.T("OK");
        RiceStrings.Cancel = Loc.T("Cancel");
        RiceStrings.Yes = Loc.T("Yes");
        RiceStrings.No = Loc.T("No");
        RiceStrings.Retry = Loc.T("Retry");
        RiceStrings.Abort = Loc.T("Abort");
        RiceStrings.Ignore = Loc.T("Ignore");
        RiceStrings.LightVariant = Loc.T("Light");
        RiceStrings.DarkVariant = Loc.T("Dark");
        RiceStrings.MarkdownCopy = Loc.T("Copy");
        RiceStrings.MarkdownCopied = Loc.T("Copied");
        RiceStrings.MarkdownFootnotes = Loc.T("Footnotes");
        RiceStrings.MarkdownBackToReference = Loc.T("Back to the reference");
        RiceStrings.ToastClose = Loc.T("Close notification");
        RiceStrings.InfoBarClose = Loc.T("Close");
        RiceStrings.CommandPalettePlaceholder = Loc.T("Type a command…");
        RiceStrings.CommandPalettePlaceholderWithModes = Loc.T("Type a command, or ? for the modes…");
        RiceStrings.CommandPaletteCommandsMode = Loc.T("Commands");
        RiceStrings.CommandPaletteNavigationMode = Loc.T("Go to a page");
        RiceStrings.CommandPaletteNoResults = Loc.T("No matching commands");
        RiceStrings.CommandPaletteNavigation = Loc.T("Go to");
        RiceStrings.TabClose = Loc.T("Close tab");
        RiceStrings.TabAdd = Loc.T("New tab");
        RiceStrings.RibbonCollapse = Loc.T("Collapse the ribbon");
        RiceStrings.RibbonExpand = Loc.T("Pin the ribbon");
        RiceStrings.RibbonGroupLauncher = Loc.T("More options");
        RiceStrings.DiffOriginal = Loc.T("Original");
        RiceStrings.DiffModified = Loc.T("Modified");
        RiceStrings.DiffPreviousChange = Loc.T("Previous change (Shift+F7)");
        RiceStrings.DiffNextChange = Loc.T("Next change (F7)");
        RiceStrings.DiffIdentical = Loc.T("The texts are identical");
        RiceStrings.DiffHiddenLines = Loc.T("{0} unchanged lines");
    }
}
