using Avalonia.Headless;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using KD.Avalonia.Rice.Controls;
using RavenCommander.Core;
using RavenCommander.Core.Localization;
using RavenCommander.Desktop.Services;

namespace RavenCommander.Desktop.Tests;

/// <summary>U04: the ribbon, its editor, and the language of the window.</summary>
public sealed partial class FileOperationWorkflowTests
{
    private static RiceRibbon RibbonOf(Views.MainWindow w) => w.FindControl<RiceRibbon>("Ribbon")!;

    private static IEnumerable<RiceRibbonTab> Tabs(Views.MainWindow w) => RibbonOf(w).ItemsSource!.Cast<RiceRibbonTab>();

    private static List<Button> RibbonButtons(Views.MainWindow w) =>
        [.. Tabs(w).SelectMany(t => t.Groups.OfType<RiceRibbonGroup>()).SelectMany(g => g.Items.OfType<Button>())];

    internal static string? LabelOf(Button b) => (b.Content as string ?? (b.Content as TextBlock)?.Text)?.Replace('\n', ' ');

    private static void Click(Button button)
    {
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
    }

    [AvaloniaFact, Requirement("U04")]
    public void Ribbon_buttons_run_their_command_and_toggles_follow_the_state()
    {
        var dir = Directory.CreateDirectory(P("ribbon")).FullName;
        File.WriteAllText(P("ribbon", ".hidden"), "");
        File.WriteAllText(P("ribbon", "shown.txt"), "");
        var (w, vm, _) = Open(dir, dir);
        Assert.Equal(["Home", "View", "Tools", "Archives", "Network"], Tabs(w).Select(t => (string)t.Header!));
        Assert.Equal("File", RibbonOf(w).ApplicationButtonContent);

        var hidden = RibbonButtons(w).OfType<RiceRibbonToggleButton>().Single(b => LabelOf(b) == "Hidden files");
        Assert.Equal(vm.Left.Model.ShowHidden, hidden.IsChecked);
        var before = vm.Left.Model.ShowHidden;
        Click(hidden);
        WaitUntil(() => vm.Left.Model.ShowHidden != before && !vm.Left.Model.IsLoading);
        Assert.Equal(!before, hidden.IsChecked);

        // a key changes the state too, and the ribbon follows
        var brief = RibbonButtons(w).OfType<RiceRibbonToggleButton>().Single(b => LabelOf(b) == "Brief");
        Assert.False(brief.IsChecked);
        Press(w, Key.F1, Avalonia.Input.RawInputModifiers.Control); // Ctrl+F1 stays the brief view, not the ribbon's
        Assert.True(vm.Left.IsBrief);
        Assert.True(brief.IsChecked);
        Assert.False(RibbonOf(w).IsMinimized);

        // F10 is still Quit, it does not show the ribbon's key tips
        var closed = false;
        vm.CloseRequested += () => closed = true;
        // F9 shows the key tips of the ribbon instead; Esc hides them, then F10 quits
        Press(w, Key.F9);
        Assert.True(RibbonOf(w).AreKeyTipsShown);
        // every button of a tab has its own key tip, also the large ones whose label is a TextBlock
        var home = Tabs(w).First().Groups.OfType<RiceRibbonGroup>().SelectMany(g => g.Items.OfType<Button>()).ToList();
        var tips = home.Select(RiceRibbon.GetKeyTip).ToList();
        Assert.All(tips, t => Assert.False(string.IsNullOrEmpty(t)));
        Assert.Equal(tips.Count, tips.Distinct().Count());
        Assert.DoesNotContain(tips, t => tips.Any(o => o != t && o!.StartsWith(t!, StringComparison.Ordinal)));
        Press(w, Key.Escape);
        Press(w, Key.Escape);
        Assert.False(RibbonOf(w).AreKeyTipsShown);
        Assert.False(closed);
        w.KeyPress(Key.F10, Avalonia.Input.RawInputModifiers.None, PhysicalKey.None, null);
        Assert.True(closed);
    }

    [AvaloniaFact, Requirement("U04")]
    public void The_ribbon_can_be_edited_saved_and_restored()
    {
        var dir = Directory.CreateDirectory(P("ribbon-edit")).FullName;
        var (w, vm, d) = Open(dir, dir);
        d.Choices.Enqueue(_ => 0);                                                 // tab: Home
        d.Choices.Enqueue(items => items.ToList().FindIndex(i => i == "Group: Clipboard"));
        d.Choices.Enqueue(_ => 0);                                                 // add command
        d.Choices.Enqueue(items => items.ToList().FindIndex(i => i.EndsWith("(panel.cursorUp)", StringComparison.Ordinal)));
        d.Choices.Enqueue(items => items.Count - 1);                               // the new button…
        d.Choices.Enqueue(_ => 5);                                                 // …becomes small
        d.Choices.Enqueue(_ => null);                                              // back to the tab
        d.Choices.Enqueue(_ => 1);                                                 // rename the tab
        d.Prompts.Enqueue("Start");
        d.Choices.Enqueue(_ => null);
        d.Choices.Enqueue(_ => null);
        Run(vm.EditRibbonAsync);

        var saved = new SettingsStore(P("config")).App.Ribbon;
        Assert.Equal("Start", saved[0].Title);
        Assert.Equal(new RibbonItemSpec("panel.cursorUp", RibbonItemSize.Small), saved[0].Groups[0].Items[^1]);
        Assert.Equal("Start", Tabs(w).First().Header);
        Assert.Contains(RibbonButtons(w), b => LabelOf(b) == "Cursor up");

        d.Choices.Enqueue(items => items.Count - 1);                               // restore
        d.Confirms.Enqueue(true);
        d.Choices.Enqueue(_ => null);
        Run(vm.EditRibbonAsync);
        Assert.Empty(vm.Settings.App.Ribbon);
        Assert.Equal("Home", Tabs(w).First().Header);
        w.Close();
    }

    [AvaloniaFact, Requirement("U04")]
    public void The_window_speaks_the_chosen_language()
    {
        var dir = Directory.CreateDirectory(P("deutsch")).FullName;
        Loc.Initialize("de", setCulture: false);
        try
        {
            var (w, vm, d) = Open(dir, dir);
            Assert.Equal("Start", Tabs(w).First().Header);
            Assert.Contains(RibbonButtons(w), b => LabelOf(b) == "Kopieren");
            Assert.Equal("Befehlszeile", Avalonia.Automation.AutomationProperties.GetName(w.FindControl<TextBox>("CommandBox")!));

            // a dialog of the view model, in German too
            d.Choices.Enqueue(_ => null);
            Run(vm.EditRibbonAsync);
            Assert.Contains("Menüband bearbeiten", d.Asked);
            w.Close();
        }
        finally
        {
            Loc.Initialize("en", setCulture: false);
        }
    }

    [AvaloniaFact, Requirement("U04")]
    public void A_language_change_asks_for_a_restart()
    {
        var dir = Directory.CreateDirectory(P("lang-change")).FullName;
        var (w, vm, d) = Open(dir, dir);
        var restarted = false;
        vm.RestartRequested = () =>
        {
            restarted = true;
            return Task.CompletedTask;
        };
        d.Choices.Enqueue(items => items.ToList().IndexOf("日本語"));
        d.Confirms.Enqueue(true);
        Run(vm.ChooseLanguageAsync);
        Assert.Equal("ja", new SettingsStore(P("config")).App.Language);
        Assert.True(restarted);
        Assert.Equal("en", Loc.Language); // the running program keeps its language until the restart
        w.Close();
    }
}
