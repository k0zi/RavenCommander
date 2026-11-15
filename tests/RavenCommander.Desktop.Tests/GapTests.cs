using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using RavenCommander.Core;
using RavenCommander.Core.Panels;
using RavenCommander.Desktop.Input;
using RavenCommander.Desktop.ViewModels;
using Location = RavenCommander.Core.Locations.Location;

namespace RavenCommander.Desktop.Tests;

/// <summary>Follow-ups of the partially done requirements.</summary>
public sealed partial class FileOperationWorkflowTests
{
    [AvaloniaFact, Requirement("P07"), Requirement("P05")]
    public void Selection_from_the_clipboard_and_secondary_sort_key()
    {
        var dir = Directory.CreateDirectory(P("gap1")).FullName;
        foreach (var (name, size) in new[] { ("a.txt", 2), ("b.txt", 1), ("c.txt", 2), ("d.md", 1) })
            File.WriteAllBytes(P("gap1", name), new byte[size]);
        File.SetLastWriteTimeUtc(P("gap1", "a.txt"), new DateTime(2024, 1, 2, 0, 0, 0, DateTimeKind.Utc));
        File.SetLastWriteTimeUtc(P("gap1", "c.txt"), new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        File.SetLastWriteTimeUtc(P("gap1", "b.txt"), new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        File.SetLastWriteTimeUtc(P("gap1", "d.md"), new DateTime(2024, 1, 5, 0, 0, 0, DateTimeKind.Utc));
        var (w, vm, d) = Open(dir, dir);
        var clipboard = (FakeClipboard)vm.Clipboard!;

        // text: names or full paths, one per line
        Run(() => clipboard.SetTextAsync($"a.txt\n{P("gap1", "d.md")}\nmissing\n"));
        Run(() => vm.ExecuteAsync(CommandIds.SelectionFromClipboard));
        Assert.Equal(["a.txt", "d.md"], vm.Left.Model.Selection.Select(n => n.Display).Order());
        // copied files win over text
        Run(() => clipboard.SetFilesAsync([Location.LocalFromPath(P("gap1", "b.txt"))], cut: false));
        Run(() => vm.ExecuteAsync(CommandIds.SelectionFromClipboard));
        Assert.Equal(["b.txt"], vm.Left.Model.Selection.Select(n => n.Display));

        vm.Left.Model.SortBy(PanelSortKey.Size);
        d.Choices.Enqueue(items => items.ToList().FindIndex(i => i.EndsWith("Modified", StringComparison.Ordinal)));
        Run(() => vm.ExecuteAsync(CommandIds.SortThenBy));
        Assert.Equal(PanelSortKey.Modified, vm.Left.Model.Sort.ThenBy);
        Assert.Equal(["..", "b.txt", "d.md", "c.txt", "a.txt"], vm.Left.Model.Items.Select(i => i.Name.Display));
        w.Close();
    }

    [AvaloniaFact, Requirement("V02")]
    public void Viewer_unpacks_bzip2_xz_and_renders_html()
    {
        var dir = Directory.CreateDirectory(P("gap2")).FullName;
        foreach (var (name, format) in new[] { ("a.txt.bz2", Archives.ArchiveFormat.TarBz2), ("b.txt.xz", Archives.ArchiveFormat.TarXz), ("c.txt.zst", Archives.ArchiveFormat.TarZst) })
        {
            using var file = File.Create(P("gap2", name));
            if (format == Archives.ArchiveFormat.TarXz)
            {
                // SharpCompress cannot write xz: use the system tool when present
                file.Dispose();
                File.Delete(P("gap2", name));
                if (!File.Exists("/usr/bin/xz"))
                    continue;
                File.WriteAllText(P("gap2", "b.txt"), "tömörített sor\n");
                System.Diagnostics.Process.Start("/usr/bin/xz", ["-q", P("gap2", "b.txt")])!.WaitForExit();
                continue;
            }
            using var packed = Archives.ArchiveFormats.Compress(file, format, System.IO.Compression.CompressionLevel.Optimal);
            packed.Write("tömörített sor\n"u8);
        }
        File.WriteAllText(P("gap2", "d.html"), "<h2>Fejezet</h2><p>Bekezdés <b>fontos</b></p>");
        var (w, vm, _) = Open(dir, dir);
        foreach (var name in new[] { "a.txt.bz2", "b.txt.xz", "c.txt.zst" }.Where(n => File.Exists(P("gap2", n))))
        {
            var viewer = new ViewerViewModel(vm.Providers, R("gap2", name), [], new Dictionary<string, string>());
            Run(() => viewer.OpenAsync());
            Assert.Null(viewer.Error);
            Assert.Equal("tömörített sor", viewer.Lines[0]);
            viewer.Dispose();
        }
        var html = new ViewerViewModel(vm.Providers, R("gap2", "d.html"), [], new Dictionary<string, string>());
        Run(() => html.OpenAsync());
        Assert.Equal(ViewerMode.Markdown, html.Mode);
        Assert.Equal("## Fejezet\n\nBekezdés **fontos**\n", html.MarkdownText);
        Run(html.ToggleSourceAsync);
        Assert.Equal(ViewerMode.Text, html.Mode);
        Assert.StartsWith("<h2>", html.Lines[0], StringComparison.Ordinal);
        html.Dispose();
        w.Close();
    }

    private string Script(string name, string body)
    {
        var path = P(name);
        File.WriteAllText(path, "#!/bin/sh\n" + body + "\n");
        File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        return path;
    }

    [AvaloniaFact, Requirement("F07")]
    public void Rename_templates_are_saved_and_names_can_be_edited_as_a_list()
    {
        var dir = Directory.CreateDirectory(P("gap3")).FullName;
        foreach (var n in new[] { "a.txt", "b.txt" })
            File.WriteAllText(P("gap3", n), n);
        var (w, vm, _) = Open(dir, dir);
        // the "editor" turns every line upper case and swaps nothing else
        var editor = Script("upper.sh", "tr a-z A-Z < \"$1\" > \"$1.new\" && mv \"$1.new\" \"$1\"");
        vm.Settings.SaveApp(vm.Settings.App with { ExternalEditor = editor });
        vm.Left.Model.Select([Core.Locations.FileName.FromString("a.txt"), Core.Locations.FileName.FromString("b.txt")]);
        Run(vm.MultiRenameAsync);
        var rename = WindowsOf(vm).Last<MultiRenameViewModel>();
        rename.NameMask = "x_[N]";
        Assert.True(rename.SaveTemplate("előtag"));
        rename.NameMask = "[N]";
        Assert.Equal(["előtag"], rename.TemplateNames);
        Assert.True(rename.LoadTemplate("előtag"));
        Assert.Equal(["x_a.txt", "x_b.txt"], rename.Rows.Select(r => r.NewName));
        // the template survives in settings.json
        Assert.Equal("x_[N]", new Services.SettingsStore(P("config")).App.RenameTemplates["előtag"].NameMask);

        Assert.True(Run(rename.EditNamesAsync));
        Assert.Equal(["X_A.TXT", "X_B.TXT"], rename.Rows.Select(r => r.NewName));
        rename.ExplicitNames = ["egy.txt"]; // a wrong number of lines is an error, nothing runs
        Assert.False(rename.CanExecute);
        rename.ExplicitNames = ["egy.txt", "ketto.txt"];
        Assert.True(Run(rename.ExecuteAsync));
        Assert.Equal(["egy.txt", "ketto.txt"], Directory.GetFiles(dir).Select(Path.GetFileName).Order());
        Assert.True(rename.DeleteTemplate("előtag"));
        Assert.Empty(rename.TemplateNames);
        w.Close();
    }

    [AvaloniaFact, Requirement("F09")]
    public void Print_sends_files_or_the_list_to_the_print_command()
    {
        var dir = Directory.CreateDirectory(P("gap4")).FullName;
        File.WriteAllText(P("gap4", "a.txt"), "első");
        File.WriteAllText(P("gap4", "b.txt"), "második");
        var spool = Directory.CreateDirectory(P("spool")).FullName;
        var (w, vm, d) = Open(dir, dir);
        // a fake lp: copies what it gets (after the "--") into the spool directory
        var lp = Script("lp.sh", $"while [ \"$1\" != -- ]; do shift; done; shift; for f; do cp \"$f\" {spool}/; done");
        vm.Settings.SaveApp(vm.Settings.App with { PrintCommand = lp + " -d proba" });
        vm.Left.Model.Select([Core.Locations.FileName.FromString("b.txt")]);
        d.Choices.Enqueue(_ => 0);
        Run(vm.PrintAsync);
        Assert.Equal("második", File.ReadAllText(Path.Combine(spool, "b.txt")));
        d.Choices.Enqueue(_ => 1);
        Run(vm.PrintAsync);
        Assert.Equal($"{dir}\n\nb.txt\n", File.ReadAllText(Path.Combine(spool, "lista.txt")));
        w.Close();
    }

    [AvaloniaFact, Requirement("F01")]
    public void Copy_goes_to_several_targets_at_once()
    {
        var dir = Directory.CreateDirectory(P("gap5")).FullName;
        File.WriteAllText(P("gap5", "a.txt"), "a");
        var t1 = Directory.CreateDirectory(P("t1")).FullName;
        var (w, vm, d) = Open(dir, dir);
        CursorTo(w, vm.Left, "a.txt");
        d.Prompts.Enqueue($"{t1}; {P("t2")}/ ");
        Run(() => vm.CopyOrMoveAsync(move: false));
        WaitUntil(() => File.Exists(P("t1", "a.txt")) && File.Exists(P("t2", "a.txt")));
        Assert.Equal(["/x;y"], MainViewModel.SplitTargets("/x;y"));        // a name with ";" stays one target
        Assert.Equal(["/a", "~/b"], MainViewModel.SplitTargets("/a ; ~/b"));
        // moving to several places is refused, nothing moves
        d.Prompts.Enqueue($"{t1}; {P("t2")}");
        Run(() => vm.CopyOrMoveAsync(move: true));
        Assert.True(File.Exists(P("gap5", "a.txt")));
        w.Close();
    }

    [AvaloniaFact, Requirement("F08")]
    public void Encoding_in_parts_and_decoding_the_first_part_restores_the_file()
    {
        var src = Directory.CreateDirectory(P("gap6")).FullName;
        var dst = Directory.CreateDirectory(P("gap6out")).FullName;
        var data = new byte[3000];
        new Random(1).NextBytes(data);
        File.WriteAllBytes(P("gap6", "d.bin"), data);
        var (w, vm, d) = Open(src, dst);
        CursorTo(w, vm.Left, "d.bin");
        d.Prompts.Enqueue("20");
        Run(() => vm.EncodeAsync("uue"));
        WaitUntil(() => File.Exists(P("gap6out", "d.bin.u04")));
        Assert.False(File.Exists(P("gap6out", "d.bin.u05")));
        File.Delete(P("gap6", "d.bin"));
        Press(w, Avalonia.Input.Key.Tab);
        WaitUntil(() => vm.Right.Model.Items.Any(i => i.Name.Display == "d.bin.uue"));
        CursorTo(w, vm.Right, "d.bin.uue");
        Run(vm.DecodeAsync);
        WaitUntil(() => File.Exists(P("gap6", "d.bin")) && new FileInfo(P("gap6", "d.bin")).Length == data.Length);
        Assert.Equal(data, File.ReadAllBytes(P("gap6", "d.bin")));
        w.Close();
    }

    [AvaloniaFact, Requirement("P04")]
    public void Branch_view_lists_the_whole_tree_flat_and_goes_back()
    {
        var dir = Directory.CreateDirectory(P("gap7")).FullName;
        Directory.CreateDirectory(P("gap7", "sub", "deep"));
        File.WriteAllText(P("gap7", "top.txt"), "");
        File.WriteAllText(P("gap7", "sub", "a.txt"), "");
        File.WriteAllText(P("gap7", "sub", "deep", "b.txt"), "");
        var other = Directory.CreateDirectory(P("gap7out")).FullName;
        var (w, vm, d) = Open(dir, other);
        Press(w, Avalonia.Input.Key.B, Avalonia.Input.RawInputModifiers.Control);
        WaitUntil(() => vm.Left.Location.Provider == Core.Providers.ResultListProvider.ProviderKey && !vm.Left.Model.IsLoading);
        Assert.Equal(["sub∕a.txt", "sub∕deep∕b.txt", "top.txt"], vm.Left.Model.Items.Where(i => !i.IsParentLink).Select(i => i.Name.Display).Order());
        // file operations act on the real files
        CursorTo(w, vm.Left, "sub∕deep∕b.txt");
        d.Prompts.Enqueue(other + "/");
        var report = PressAndFinish(w, vm, Avalonia.Input.Key.F5);
        Assert.Empty(report.Failures);
        Assert.True(File.Exists(P("gap7out", "b.txt")));
        Press(w, Avalonia.Input.Key.B, Avalonia.Input.RawInputModifiers.Control);
        WaitUntil(() => vm.Left.Location == Location.LocalFromPath(dir));
        w.Close();
    }

    [AvaloniaFact, Requirement("P04")]
    public void Thumbnail_view_tiles_step_by_rows_and_decode_images_lazily()
    {
        var dir = Directory.CreateDirectory(P("gap8")).FullName;
        for (var i = 0; i < 12; i++)
            File.WriteAllBytes(P("gap8", $"k{i:D2}.png"), [1, 2, 3]);
        File.WriteAllText(P("gap8", "notes.txt"), "x");
        var decoded = new System.Collections.Concurrent.ConcurrentBag<long>();
        var original = ViewModels.ThumbnailCache.Decode;
        ViewModels.ThumbnailCache.Decode = (stream, width) => { decoded.Add(stream.Length); return null; };
        try
        {
            var (w, vm, _) = Open(dir, dir);
            Press(w, Avalonia.Input.Key.F1, Avalonia.Input.RawInputModifiers.Control | Avalonia.Input.RawInputModifiers.Shift);
            Assert.True(vm.Left.IsThumbnails);
            Assert.False(vm.Left.IsDetailed);
            WaitUntil(() => vm.Left.TilesPerRow > 1);
            var perRow = vm.Left.TilesPerRow;
            vm.Left.Model.SetCursor(0);
            Press(w, Avalonia.Input.Key.Down);
            Assert.Equal(perRow, vm.Left.Model.CursorIndex);
            Press(w, Avalonia.Input.Key.Right);
            Assert.Equal(perRow + 1, vm.Left.Model.CursorIndex);
            // the visible image tiles were decoded in the background; text files never are
            WaitUntil(() => !decoded.IsEmpty);
            Assert.All(decoded, length => Assert.Equal(3, length));
            Assert.False(vm.Left.Rows.Single(r => r.FullName == "notes.txt").HasThumbnail);
            Press(w, Avalonia.Input.Key.F2, Avalonia.Input.RawInputModifiers.Control);
            Assert.True(vm.Left.IsDetailed);
            w.Close();
        }
        finally
        {
            ViewModels.ThumbnailCache.Decode = original;
        }
    }

    [AvaloniaFact, Requirement("A02")]
    public void Packing_with_seven_zip_asks_password_and_volume_size()
    {
        if (!Archives.SevenZipTool.IsAvailable)
            return; // 7-Zip is not installed: the formats are not offered
        var dir = Directory.CreateDirectory(P("gap9")).FullName;
        var outDir = Directory.CreateDirectory(P("gap9out")).FullName;
        File.WriteAllText(P("gap9", "a.txt"), "alpha");
        var (w, vm, d) = Open(dir, outDir);
        CursorTo(w, vm.Left, "a.txt");
        d.Choices.Enqueue(items => items.ToList().IndexOf("7z (7-Zip)"));
        d.Choices.Enqueue(_ => 0);
        d.Passwords.Enqueue(("titok", true));
        d.Prompts.Enqueue("0");
        d.Prompts.Enqueue("a.7z");
        Run(vm.PackAsync);
        WaitUntil(() => File.Exists(P("gap9out", "a.7z")));
        Assert.Empty(Directory.GetDirectories(outDir)); // the temporary directory is gone
        w.Close();
    }

    [AvaloniaFact, Requirement("V03")]
    public void Editor_window_edits_rectangular_blocks_and_stays_in_sync_with_the_document()
    {
        var dir = Directory.CreateDirectory(P("gap10")).FullName;
        File.WriteAllText(P("gap10", "t.txt"), "abc\ndef\nghi\n");
        var (w, vm, _) = Open(dir, dir);
        Run(() => vm.Editor.OpenAsync(R("gap10", "t.txt")));
        var editor = new Views.EditorWindow { DataContext = vm.Editor };
        editor.Show();
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        var code = editor.Editor;
        Assert.Equal("abc\ndef\nghi\n", code.Text);
        code.TextArea.Focus();

        void Key(Avalonia.Input.Key key, Avalonia.Input.RawInputModifiers mods = Avalonia.Input.RawInputModifiers.None)
        {
            editor.KeyPress(key, mods, Avalonia.Input.PhysicalKey.None, null);
            editor.KeyRelease(key, mods, Avalonia.Input.PhysicalKey.None, null);
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        }

        // Alt+Shift+arrows: a one-column block over three lines; typing replaces it on every line
        code.CaretOffset = 0;
        const Avalonia.Input.RawInputModifiers altShift = Avalonia.Input.RawInputModifiers.Alt | Avalonia.Input.RawInputModifiers.Shift;
        Key(Avalonia.Input.Key.Right, altShift);
        Key(Avalonia.Input.Key.Down, altShift);
        Key(Avalonia.Input.Key.Down, altShift);
        Assert.True(editor.HasRectangularSelection);
        editor.KeyTextInput("X");
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Assert.Equal("Xbc\nXef\nXhi\n", code.Text);
        Assert.Equal(code.Text, vm.Editor.Current!.Text); // the document follows the editor
        Assert.True(vm.Editor.Current.IsModified);

        // and the editor follows the document (go to line, replace done by the view model)
        vm.Editor.GoToLine(3);
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Assert.Equal(3, code.Document.GetLineByOffset(code.CaretOffset).LineNumber);
        vm.Editor.Current.Text = "új szöveg\n";
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Assert.Equal("új szöveg\n", code.Text);
        code.Undo(); // the replacement is one undo step
        Assert.Equal("Xbc\nXef\nXhi\n", vm.Editor.Current.Text);

        // Insert: overwrite mode in the editor
        Key(Avalonia.Input.Key.Insert);
        Assert.True(code.TextArea.OverstrikeMode);
        editor.Close();
        w.Close();
    }
}
