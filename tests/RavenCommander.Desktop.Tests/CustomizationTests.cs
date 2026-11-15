using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using RavenCommander.Core;
using RavenCommander.Desktop.Services;

namespace RavenCommander.Desktop.Tests;

public sealed partial class FileOperationWorkflowTests
{
    [AvaloniaFact, Requirement("U04")]
    public void Ribbon_function_bar_language_and_help_are_customizable()
    {
        var dir = Directory.CreateDirectory(P("cust")).FullName;
        new SettingsStore(P("config")).SaveApp(new AppSettings
        {
            FunctionBar = [new FunctionButton("F3 Néz", "file.view"), new FunctionButton("Trash", "file.trashBrowse")],
            Language = "en",
        });
        var (w, vm, _) = Open(dir, dir);
        // no classic menu: the ribbon holds the commands, also those of the former Mark, Commands and View menus
        Assert.Empty(w.GetVisualDescendants().OfType<Menu>());
        var onRibbon = vm.RibbonCommands();
        Assert.Superset(new HashSet<string> { "file.copy", "select.markAndMeasure", "places.volumeLeft", "places.volumeRight",
            "shell.insertName", "shell.insertPath", "tab.openCursor", "tab.next", "tab.previous" }, onRibbon);
        var ribbon = w.FindControl<KD.Avalonia.Rice.Controls.RiceRibbon>("Ribbon")!;
        var copy = ribbon.ItemsSource!.Cast<KD.Avalonia.Rice.Controls.RiceRibbonTab>().First().Groups
            .OfType<KD.Avalonia.Rice.Controls.RiceRibbonGroup>().SelectMany(g => g.Items.OfType<Button>())
            .First(b => LabelOf(b) == "Copy");
        Assert.Equal("Copy (F5)", ToolTip.GetTip(copy));
        var bar = w.FindControl<Avalonia.Controls.Primitives.UniformGrid>("FunctionBar")!;
        Assert.Equal(["F3 Néz", "Trash"], bar.Children.OfType<Button>().Select(b => LabelOf(b)));

        Press(w, Key.F1);
        Assert.Contains("help:panel", ((FakeWindows)vm.Windows!).Shown);
        w.Close();
    }

    /// <summary>
    /// U06 through the real accessibility bus: the program runs on a virtual display (Xvfb) in its own D-Bus
    /// session with AT-SPI on, and a Python AT-SPI client reads what a screen reader would. Opt-in
    /// (RC_TEST_ATSPI=1): it needs Xvfb, dbus-run-session, at-spi2-core and python3-gi with Atspi.
    /// </summary>
    [Fact, Requirement("U06")]
    public async Task A_screen_reader_hears_names_not_type_names()
    {
        if (Environment.GetEnvironmentVariable("RC_TEST_ATSPI") != "1")
        {
            Assert.Skip("Set RC_TEST_ATSPI=1 (needs Xvfb, dbus-run-session and python3-gi Atspi).");
            return;
        }
        var home = Directory.CreateDirectory(P("atspi-home")).FullName;
        var left = Directory.CreateDirectory(P("atspi-left")).FullName;
        File.WriteAllText(Path.Combine(left, "olvasható.txt"), "x");
        var app = Path.Combine(AppContext.BaseDirectory, "ravencommander.dll");
        var script = Path.Combine(AppContext.BaseDirectory, "fixtures", "atspi_check.py");
        static string Q(string s) => "'" + s.Replace("'", "'\\''", StringComparison.Ordinal) + "'";
        var shell = $"""
            gdbus call --session --dest org.a11y.Bus --object-path /org/a11y/bus --method org.freedesktop.DBus.Properties.Set org.a11y.Status IsEnabled '<true>' >/dev/null 2>&1
            export HOME={Q(home)} XDG_CONFIG_HOME={Q(home)}/.config XDG_STATE_HOME={Q(home)}/.state XDG_DATA_HOME={Q(home)}/.data
            xvfb-run -a dotnet {Q(app)} --new-instance {Q(left)} {Q(left)} >/dev/null 2>&1 &
            python3 {Q(script)} RavenCommander 90; rc=$?
            kill %1 2>/dev/null; exit $rc
            """;
        var psi = new System.Diagnostics.ProcessStartInfo("dbus-run-session") { RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var a in new[] { "--", "bash", "-c", shell })
            psi.ArgumentList.Add(a);
        using var process = System.Diagnostics.Process.Start(psi)!;
        var output = process.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken);
        _ = process.StandardError.ReadToEndAsync(TestContext.Current.CancellationToken);
        using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken))
        {
            timeout.CancelAfter(TimeSpan.FromMinutes(3));
            await process.WaitForExitAsync(timeout.Token);
        }
        var lines = (await output).Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l.Split('\t') is [var r, var n] ? (Role: r, Name: n) : (Role: l, Name: "")).ToList();
        Assert.True(process.ExitCode == 0 && lines.Count > 0, $"exit {process.ExitCode}: the program did not appear on the accessibility bus");

        // nothing is announced by a type name ("Material.Icons.Avalonia.MaterialIcon", "…ViewModels.PanelRowViewModel")
        var typeNames = lines.Where(l => System.Text.RegularExpressions.Regex.IsMatch(l.Name, @"^[A-Z]\w*(\.\w+){2,}$") || l.Name is "ListBox" or "Thumb" or "GridSplitter" || l.Name.StartsWith("Rice", StringComparison.Ordinal)).ToList();
        Assert.True(typeNames.Count == 0, "type names: " + string.Join(", ", typeNames.Select(l => $"{l.Role}: {l.Name}")));
        Assert.Contains(lines, l => l.Role == "list item" && l.Name.StartsWith("olvasható.txt, 1 byte,", StringComparison.Ordinal));
        Assert.Contains(lines, l => l.Role == "list" && l.Name == "File list: " + left);
        Assert.Contains(lines, l => l.Role == "button" && l.Name == "Close");
        Assert.DoesNotContain(lines, l => l.Name == "Main menu");
        Assert.Contains(lines, l => l.Role == "entry" && l.Name == "Command line");
        // the ribbon: its tabs and its buttons by their labels
        var all = string.Join("\n", lines.Select(l => $"{l.Role}: {l.Name}"));
        Assert.True(lines.Any(l => l.Role == "page tab" && l.Name == "Home"), all);
        Assert.True(lines.Any(l => l.Role is "button" or "push button" && l.Name == "Copy"), all);
        Assert.True(lines.Any(l => l.Role == "list" && l.Name == "Clipboard"), all); // a ribbon group by its header
        Assert.DoesNotContain(lines, l => l.Role is "button" or "list item" or "menu item" && l.Name.Length == 0);
    }

    [AvaloniaFact, Requirement("U06")]
    public void Zoom_scales_the_panels_and_controls_have_accessible_names()
    {
        var dir = Directory.CreateDirectory(P("zoom")).FullName;
        var (w, vm, _) = Open(dir, dir);
        var left = w.FindControl<Views.PanelSideView>("LeftSideView")!;
        var before = left.FontSize;
        Press(w, Key.OemPlus, RawInputModifiers.Control);
        Press(w, Key.OemPlus, RawInputModifiers.Control);
        Assert.Equal(1.2, vm.Zoom, 2);
        Assert.True(left.FontSize > before);
        Assert.Equal(vm.PanelFontSize, left.FontSize);
        Press(w, Key.D0, RawInputModifiers.Control);
        Assert.Equal(1, vm.Zoom);
        Assert.Equal(1, vm.Settings.App.Zoom);

        Assert.Equal("Command line", AutomationProperties.GetName(w.FindControl<TextBox>("CommandBox")!));
        Assert.Equal("Ribbon", AutomationProperties.GetName(w.FindControl<KD.Avalonia.Rice.Controls.RiceRibbon>("Ribbon")!));
        w.Close();
    }
}
