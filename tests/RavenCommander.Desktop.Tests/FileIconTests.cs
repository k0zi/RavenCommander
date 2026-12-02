using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Platform;
using Avalonia.VisualTree;
using KD.Avalonia.Rice.Controls;
using RavenCommander.Core;
using RavenCommander.Core.Locations;
using RavenCommander.Core.Panels;
using RavenCommander.Desktop.Services;
using RavenCommander.Desktop.ViewModels;

namespace RavenCommander.Desktop.Tests;

/// <summary>P04: the Nerd Font icons before the file names, and their switch.</summary>
public sealed partial class FileOperationWorkflowTests
{
    private static PanelItem Item(string name, FileKind kind = FileKind.File, uint mode = 0b110_100_100, FileKind? target = null) =>
        new(new FileEntry
        {
            Name = FileName.FromString(name),
            Kind = kind,
            Mode = mode,
            LinkTargetKind = kind == FileKind.SymbolicLink ? target : null,
        });

    [Fact, Requirement("P04")]
    public void Settings_of_an_older_version_keep_the_defaults_of_the_missing_keys()
    {
        var directory = Directory.CreateTempSubdirectory("raven-settings").FullName;
        try
        {
            // 26.12.1 wrote ShowFileIcons = false when it met a file without the key
            File.WriteAllText(Path.Combine(directory, "settings.json"), """{ "KeyProfile": "mc", "ShowFileIcons": false }""");
            var app = new SettingsStore(directory).App;
            Assert.Equal("mc", app.KeyProfile);
            Assert.True(app.ShowFileIcons);
            Assert.True(app.RestoreSession);
            Assert.Equal(1, app.Zoom);
            Assert.Empty(app.ViewProfiles);

            new SettingsStore(directory).SaveApp(app with { ShowFileIcons = false });
            Assert.False(new SettingsStore(directory).App.ShowFileIcons);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact, Requirement("P04")]
    public void File_icons_follow_kind_name_and_extension()
    {
        var plain = FileIcons.Of(Item("notes"));
        var folder = FileIcons.Of(Item("photos", FileKind.Directory));

        Assert.Equal(char.ConvertFromUtf32(0xF0737), FileIcons.Of(PanelItem.ParentLink).Glyph); // nf-md-arrow_up_bold
        Assert.NotEqual(plain, folder);
        Assert.Equal(folder, FileIcons.Of(Item("other", FileKind.Directory)));
        Assert.NotEqual(folder, FileIcons.Of(Item(".git", FileKind.Directory)));
        // a link to a directory is a folder too, a broken link is red
        Assert.Equal(folder.Color, FileIcons.Of(Item("link", FileKind.SymbolicLink, target: FileKind.Directory)).Color);
        Assert.Equal("#D9534F", FileIcons.Of(Item("gone", FileKind.SymbolicLink)).Color);

        // extensions ignore the case; unknown ones get the plain file icon
        var cs = FileIcons.Of(Item("Program.cs"));
        Assert.NotEqual(plain, cs);
        Assert.Equal(cs, FileIcons.Of(Item("OLD.CS")));
        Assert.Equal(plain, FileIcons.Of(Item("data.qqq")));
        Assert.Equal(FileIcons.Of(Item("a.zip")), FileIcons.Of(Item("b.tar.gz")));

        // well-known names win over the extension; the executable bit and special files have their own icons
        Assert.NotEqual(plain, FileIcons.Of(Item("Makefile")));
        Assert.NotEqual(FileIcons.Of(Item("x.md")), FileIcons.Of(Item("README.md")));
        Assert.NotEqual(plain, FileIcons.Of(Item("run", mode: 0b111_101_101)));
        Assert.Equal(cs, FileIcons.Of(Item("tool.cs", mode: 0b111_101_101)));
        Assert.NotEqual(plain, FileIcons.Of(Item("fifo", FileKind.Fifo)));
    }

    [AvaloniaFact, Requirement("P04")]
    public void The_bundled_font_has_every_file_icon()
    {
        using var stream = AssetLoader.Open(new Uri("avares://ravencommander/Assets/Fonts/SymbolsNerdFont-Regular.ttf"));
        using var typeface = SkiaSharp.SKTypeface.FromStream(stream);
        Assert.NotNull(typeface);
        Assert.Equal("Symbols Nerd Font", typeface.FamilyName); // the name after '#' in App.axaml's FileIconFont

        var icons = FileIcons.All.ToList();
        Assert.True(icons.Count > 100);
        foreach (var icon in icons)
        {
            Assert.Matches("^#[0-9A-F]{6}$", icon.Color);
            var codePoint = char.ConvertToUtf32(icon.Glyph, 0);
            Assert.True(typeface.ContainsGlyph(codePoint), $"U+{codePoint:X} is missing from the font");
        }
    }

    [AvaloniaFact, Requirement("P04")]
    public void File_icons_show_before_the_names_and_the_ribbon_switches_them_off()
    {
        var dir = Directory.CreateDirectory(P("icons")).FullName;
        File.WriteAllText(P("icons", "Program.cs"), "");
        Directory.CreateDirectory(P("icons", "sub"));
        var (w, vm, _) = Open(dir, dir);

        TextBlock IconOf(string name) => w.GetVisualDescendants().OfType<TextBlock>()
            .Where(t => t.Classes.Contains("icon"))
            .First(t => t.DataContext is PanelRowViewModel row && row.FullName == name);

        Assert.True(vm.ShowFileIcons);
        var icon = IconOf("Program.cs");
        Assert.Equal(FileIcons.Of(Item("Program.cs")).Glyph, icon.Text);
        Assert.True(icon.IsEffectivelyVisible);
        Assert.Contains("Symbols Nerd Font", icon.FontFamily.ToString());
        Assert.Equal(Avalonia.Media.Color.Parse(FileIcons.Of(Item("Program.cs")).Color), ((Avalonia.Media.ISolidColorBrush)icon.Foreground!).Color);

        var toggle = RibbonButtons(w).OfType<RiceRibbonToggleButton>().Single(b => LabelOf(b) == "File icons");
        Assert.True(toggle.IsChecked);
        Click(toggle);
        Assert.False(vm.ShowFileIcons);
        Assert.False(toggle.IsChecked);
        Assert.False(IconOf("Program.cs").IsEffectivelyVisible);
        Assert.False(new SettingsStore(P("config")).App.ShowFileIcons);

        Click(toggle);
        Assert.True(vm.ShowFileIcons);
        Assert.True(IconOf("sub").IsEffectivelyVisible);
    }
}
