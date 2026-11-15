using System.Text;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using RavenCommander.Core;
using RavenCommander.Core.Locations;
using RavenCommander.Core.Operations;
using RavenCommander.Core.Providers;
using RavenCommander.Core.Text;
using RavenCommander.Desktop.Services;
using RavenCommander.Desktop.ViewModels;
using Location = RavenCommander.Core.Locations.Location;

namespace RavenCommander.Desktop.Tests;

public sealed partial class FileOperationWorkflowTests
{
    private static FakeWindows WindowsOf(MainViewModel vm) => (FakeWindows)vm.Windows!;

    private static void Run(Func<Task> action)
    {
        var task = action();
        WaitUntil(() => task.IsCompleted);
        task.GetAwaiter().GetResult();
    }

    private static T Run<T>(Func<Task<T>> action)
    {
        var task = action();
        WaitUntil(() => task.IsCompleted);
        return task.GetAwaiter().GetResult();
    }

    private FileRef R(params string[] parts)
    {
        var l = Location.LocalFromPath(P(parts));
        return new FileRef(l.Parent!, l.Name!.Value);
    }

    [AvaloniaFact, Requirement("S01"), Requirement("S02"), Requirement("P10")]
    public void Search_results_become_a_panel_whose_files_can_be_copied_and_viewed()
    {
        var src = Directory.CreateDirectory(P("s")).FullName;
        var dst = Directory.CreateDirectory(P("d")).FullName;
        Directory.CreateDirectory(P("s", "a"));
        Directory.CreateDirectory(P("s", "b"));
        File.WriteAllText(P("s", "a", "x.log"), "error: disk full\n");
        File.WriteAllText(P("s", "b", "x.log"), "all good\n");
        File.WriteAllText(P("s", "b", "y.txt"), "error too\n");
        var (w, vm, _) = Open(src, dst);

        Press(w, Key.F7, RawInputModifiers.Alt);
        var search = WindowsOf(vm).Last<SearchViewModel>();
        search.NamePattern = "*.log";
        search.ContentText = "error";
        Run(search.StartAsync);
        Assert.Equal([P("s", "a", "x.log")], search.Results.Select(r => r.Path));
        Assert.Equal("1: error: disk full", search.Results[0].Detail);

        search.FeedToPanelCommand.Execute(null);
        WaitUntil(() => vm.Left.Location.Provider == ResultListProvider.ProviderKey && !vm.Left.Model.IsLoading);
        Assert.Equal(["a∕x.log"], Names(vm.Left));

        // F5 copies the real file; F3 views it
        CursorTo(w, vm.Left, "a∕x.log");
        dialogs(vm).Prompts.Enqueue(dst + "/");
        var report = PressAndFinish(w, vm, Key.F5);
        Assert.Empty(report.Failures);
        Assert.Equal("error: disk full\n", File.ReadAllText(P("d", "x.log")));
        Press(w, Key.F3);
        WaitUntil(() => WindowsOf(vm).Shown.OfType<ViewerViewModel>().Any());
        var viewer = WindowsOf(vm).Last<ViewerViewModel>();
        Assert.Equal(["error: disk full"], viewer.Lines.Where(l => l.Length > 0));

        // a search on the result panel can refine it
        Press(w, Key.F7, RawInputModifiers.Alt);
        var refine = WindowsOf(vm).Last<SearchViewModel>();
        Assert.True(refine.SearchInResults);
        refine.ContentText = "nothing like this";
        Run(refine.StartAsync);
        Assert.Empty(refine.Results);
        w.Close();
    }

    private static FakeDialogs dialogs(MainViewModel vm) => (FakeDialogs)vm.Dialogs!;

    [AvaloniaFact, Requirement("V01"), Requirement("V02")]
    public void Viewer_pages_finds_switches_to_hex_and_steps_through_files()
    {
        var dir = Directory.CreateDirectory(P("v")).FullName;
        File.WriteAllText(P("v", "a.txt"), string.Join('\n', Enumerable.Range(1, 200).Select(i => $"sor {i}")) + "\n");
        File.WriteAllBytes(P("v", "b.bin"), [0, 1, 2, 3, 0x41]);
        var (w, vm, _) = Open(dir, dir);
        CursorTo(w, vm.Left, "a.txt");
        Press(w, Key.F3);
        WaitUntil(() => WindowsOf(vm).Shown.OfType<ViewerViewModel>().Any());
        var viewer = WindowsOf(vm).Last<ViewerViewModel>();
        viewer.PageLines = 10;
        viewer.Refresh();
        Assert.Equal(ViewerMode.Text, viewer.Mode);
        Assert.Equal("sor 1", viewer.Lines[0]);
        viewer.PageDown();
        Assert.Equal("sor 10", viewer.Lines[0]);
        Assert.True(viewer.GoTo("150"));
        Assert.Equal("sor 150", viewer.Lines[0]);
        Assert.True(viewer.Find("SOR 42", hex: false, caseSensitive: false, backward: true));
        Assert.Equal("sor 42", viewer.Lines[0]);
        viewer.ToggleHex();
        Assert.Matches("^[0-9A-F]{10}  ", viewer.Lines[0]);
        viewer.End();
        Assert.Equal(ViewerMode.Hex, viewer.Mode);

        Assert.True(Run(() => viewer.NextFileAsync(1)));
        Assert.Equal("b.bin", viewer.File.Name.Display);
        Assert.Equal(ViewerMode.Hex, viewer.Mode); // binary
        Assert.StartsWith("0000000000  00 01 02 03 41", viewer.Lines[0], StringComparison.Ordinal);

        // following a growing file
        Assert.True(Run(() => viewer.NextFileAsync(-1)));
        viewer.Follow = true;
        File.AppendAllText(P("v", "a.txt"), "új sor a végén\n");
        viewer.Tick();
        Assert.Contains("új sor a végén", viewer.Lines);
        viewer.Dispose();
        w.Close();
    }

    [AvaloniaFact, Requirement("V03"), Requirement("V04")]
    public void Editor_keeps_format_detects_external_changes_and_follows_the_save_strategy()
    {
        var dir = Directory.CreateDirectory(P("e")).FullName;
        var latin2 = TextEncodings.Get("iso-8859-2");
        File.WriteAllBytes(P("e", "doc.txt"), latin2.GetBytes("első\r\nmásodik\r\n"));
        new Linux.FileSystem.LocalFileSystemProvider().MakeLinkAsync(Location.LocalFromPath(dir), FileName.FromString("hard.txt"),
            LinkKind.Hard, Location.LocalFromPath(P("e", "doc.txt")).ToPathBytes(), CancellationToken.None).GetAwaiter().GetResult();
        var (w, vm, _) = Open(dir, dir);
        CursorTo(w, vm.Left, "doc.txt");
        Press(w, Key.F4);
        WaitUntil(() => WindowsOf(vm).Shown.OfType<EditorViewModel>().Any());
        var editor = vm.Editor;
        var doc = editor.Current!;
        Assert.Equal("első\nmásodik\n", doc.Text);
        doc.Text = doc.Text.Replace("második", "harmadik", StringComparison.Ordinal);
        Assert.True(doc.IsModified);

        // someone else changed the file: saving asks, and "no" keeps the other version
        File.SetLastWriteTimeUtc(P("e", "doc.txt"), DateTime.UtcNow.AddMinutes(5));
        var asked = new List<string>();
        editor.Confirm = (title, _) =>
        {
            asked.Add(title);
            return Task.FromResult(false);
        };
        Assert.False(Run(() => editor.SaveAsync()));
        Assert.Contains("External change", asked);
        editor.Confirm = (_, _) => Task.FromResult(true);

        // in place: the inode (and the hard link) stays
        editor.SaveStrategy = SaveStrategy.InPlace;
        var inode = Inode(P("e", "doc.txt"));
        Assert.True(Run(() => editor.SaveAsync()));
        Assert.Equal(latin2.GetBytes("első\r\nharmadik\r\n"), File.ReadAllBytes(P("e", "doc.txt")));
        Assert.Equal(inode, Inode(P("e", "doc.txt")));
        Assert.Equal(File.ReadAllBytes(P("e", "doc.txt")), File.ReadAllBytes(P("e", "hard.txt")));

        // temp + rename: a new inode, reported
        editor.SaveStrategy = SaveStrategy.TempAndRename;
        doc.Text += "negyedik\n";
        Assert.True(Run(() => editor.SaveAsync()));
        Assert.NotEqual(inode, Inode(P("e", "doc.txt")));
        Assert.Contains("hard links were split", editor.StatusText, StringComparison.Ordinal);

        // backup keeps the previous version as name~
        editor.SaveStrategy = SaveStrategy.Backup;
        doc.Text += "ötödik\n";
        Assert.True(Run(() => editor.SaveAsync()));
        Assert.EndsWith("negyedik\r\n", latin2.GetString(File.ReadAllBytes(P("e", "doc.txt~"))), StringComparison.Ordinal);
        Assert.EndsWith("ötödik\r\n", latin2.GetString(File.ReadAllBytes(P("e", "doc.txt"))), StringComparison.Ordinal);
        w.Close();
    }

    private static ulong Inode(string path) =>
        new Linux.FileSystem.LocalFileSystemProvider().StatAsync(Location.LocalFromPath(Path.GetDirectoryName(path)!),
            FileName.FromString(Path.GetFileName(path)), CancellationToken.None).GetAwaiter().GetResult().Identity!.Value.Inode;

    [AvaloniaFact, Requirement("V03")]
    public void Editor_saves_through_symlinks_and_has_macros_filters_completion_and_tags()
    {
        var dir = Directory.CreateDirectory(P("ed")).FullName;
        File.WriteAllText(P("ed", "real.c"), "int counter;\nint main() { return 0; }\n");
        File.CreateSymbolicLink(P("ed", "link.c"), "real.c");
        File.WriteAllText(P("ed", "tags"), "main\treal.c\t2;\"\tf\n");
        File.WriteAllText(P("ed", "lines.txt"), "b\na\nc\n");
        var (w, vm, _) = Open(dir, dir);
        var editor = vm.Editor;
        editor.Confirm = (_, _) => Task.FromResult(true);

        var doc = Run(() => editor.OpenAsync(R("ed", "link.c")));
        doc.Text = "int counter;\nint main() { return co; }\n";
        doc.CaretIndex = doc.Text.IndexOf("co;", StringComparison.Ordinal) + 2;
        doc.SelectionStart = doc.SelectionEnd = doc.CaretIndex;
        Assert.Equal(["counter"], editor.CompletionsAtCaret());
        editor.Complete("counter");
        Assert.Contains("return counter;", doc.Text, StringComparison.Ordinal);
        Assert.True(Run(() => editor.SaveAsync()));
        Assert.Equal("real.c", new FileInfo(P("ed", "link.c")).LinkTarget); // still a link
        Assert.Contains("return counter;", File.ReadAllText(P("ed", "real.c")), StringComparison.Ordinal);

        // a macro types the same again
        doc.CaretIndex = doc.SelectionStart = doc.SelectionEnd = 0;
        editor.ToggleRecording();
        editor.Insert("// ");
        editor.ToggleRecording();
        editor.GoToLine(2);
        editor.PlayMacro();
        Assert.StartsWith("// int counter;\n// int main()", doc.Text, StringComparison.Ordinal);

        // ctags: the definition of "main"
        doc.CaretIndex = doc.Text.IndexOf("main", StringComparison.Ordinal) + 1;
        Assert.True(Run(editor.GoToTagAsync));
        Assert.Equal(2, editor.Current!.CurrentLine);

        // an external filter sorts the whole text
        var lines = Run(() => editor.OpenAsync(R("ed", "lines.txt")));
        lines.SelectionStart = lines.SelectionEnd = 0;
        Run(() => editor.FilterAsync("sort"));
        Assert.Equal("a\nb\nc\n", lines.Text);
        editor.FindText = "[ab]";
        editor.FindRegex = true;
        editor.ReplaceText = "x";
        Assert.Equal(2, editor.ReplaceAll());
        w.Close();
    }

    [AvaloniaFact, Requirement("S05")]
    public void Diff_takes_blocks_both_ways_and_refuses_to_overwrite_a_changed_original()
    {
        var dir = Directory.CreateDirectory(P("df")).FullName;
        File.WriteAllText(P("df", "old.txt"), "one\ntwo\nthree\nfour\n");
        File.WriteAllText(P("df", "new.txt"), "one\nTWO\nthree\nfour\nfive\n");
        File.WriteAllBytes(P("df", "a.bin"), [0, 1, 2, 3]);
        File.WriteAllBytes(P("df", "b.bin"), [0, 9, 2]);
        var (w, vm, _) = Open(dir, dir);
        vm.Left.Model.Select([FileName.FromString("old.txt"), FileName.FromString("new.txt")]);
        Press(w, Key.D, RawInputModifiers.Control | RawInputModifiers.Shift);
        WaitUntil(() => WindowsOf(vm).Shown.OfType<DiffViewModel>().Any());
        var diff = WindowsOf(vm).Last<DiffViewModel>();
        var (left, right) = diff.Left!.File.Name.Display == "new.txt" ? ("new.txt", "old.txt") : ("old.txt", "new.txt");
        Assert.Equal(2, diff.Changes().Count);

        diff.Take(0, toRight: true); // the first change from left to right
        Assert.Single(diff.Changes());
        Assert.True(diff.HasChanges);
        Assert.True(Run(() => diff.SaveAsync()));
        Assert.Equal(File.ReadAllLines(P("df", left)).Take(2), File.ReadAllLines(P("df", right)).Take(2));

        diff.Take(0, toRight: false); // and the other one back
        File.AppendAllText(P("df", left), "changed elsewhere\n");
        File.SetLastWriteTimeUtc(P("df", left), DateTime.UtcNow.AddMinutes(1));
        diff.Confirm = (_, _) => Task.FromResult(false);
        Assert.False(Run(() => diff.SaveAsync()));
        Assert.EndsWith("changed elsewhere\n", File.ReadAllText(P("df", left)), StringComparison.Ordinal);

        var binary = new DiffViewModel(vm.Providers);
        Run(() => binary.OpenAsync(R("df", "a.bin"), R("df", "b.bin")));
        Assert.True(binary.IsBinary);
        Assert.Equal(["0x00000001: 01 ↔ 09", "0x00000003: 03 ↔ --"], binary.ByteDifferences.Select(d => d.ToString()));
        w.Close();
    }

    [AvaloniaFact, Requirement("F07")]
    public void Multi_rename_window_previews_renames_and_undoes()
    {
        var dir = Directory.CreateDirectory(P("mr")).FullName;
        foreach (var n in new[] { "b.JPG", "a.JPG", "keep.txt" })
            File.WriteAllText(P("mr", n), n);
        var (w, vm, _) = Open(dir, dir);
        vm.Left.Model.Select([FileName.FromString("a.JPG"), FileName.FromString("b.JPG")]);
        Press(w, Key.M, RawInputModifiers.Control);
        WaitUntil(() => WindowsOf(vm).Shown.OfType<MultiRenameViewModel>().Any());
        var rename = WindowsOf(vm).Last<MultiRenameViewModel>();
        rename.NameMask = "kep_[C]";
        rename.CounterWidth = "2";
        rename.ExtensionMask = "[E]";
        rename.CaseIndex = 1;
        Assert.Equal(["kep_01.jpg", "kep_02.jpg"], rename.Rows.Select(r => r.NewName));
        rename.NameMask = "keep";
        rename.ExtensionMask = "txt";
        Assert.All(rename.Rows, r => Assert.True(r.HasError));
        Assert.False(rename.CanExecute);
        rename.NameMask = "kep_[C]";
        rename.ExtensionMask = "[E]";
        Assert.True(Run(rename.ExecuteAsync));
        WaitUntil(() => Names(vm.Left).Contains("kep_01.jpg"));
        Assert.Equal("a.JPG", File.ReadAllText(P("mr", "kep_01.jpg")));
        Assert.False(rename.CanExecute);
        Assert.True(Run(rename.UndoAsync));
        Assert.Equal(["a.JPG", "b.JPG", "keep.txt"], Directory.GetFiles(dir).Select(Path.GetFileName).Order());
        w.Close();
    }

    [AvaloniaFact, Requirement("S04")]
    public void Compare_directories_marks_both_panels()
    {
        var l = Directory.CreateDirectory(P("cl")).FullName;
        var r = Directory.CreateDirectory(P("cr")).FullName;
        File.WriteAllText(P("cl", "same"), "x");
        File.WriteAllText(P("cr", "same"), "x");
        File.SetLastWriteTimeUtc(P("cl", "same"), new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        File.SetLastWriteTimeUtc(P("cr", "same"), new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        File.WriteAllText(P("cl", "only-left"), "");
        File.WriteAllText(P("cr", "only-right"), "");
        var (w, vm, d) = Open(l, r);
        d.Choices.Enqueue(_ => 1);
        Press(w, Key.F2, RawInputModifiers.Shift);
        WaitUntil(() => vm.Left.Model.Selection.Count == 1 && vm.Right.Model.Selection.Count == 1);
        Assert.Equal("only-left", vm.Left.Model.Selection.Single().Display);
        Assert.Equal("only-right", vm.Right.Model.Selection.Single().Display);
        w.Close();
    }

    [AvaloniaFact, Requirement("F08")]
    public void Tools_split_merge_and_checksums_run_as_jobs()
    {
        var l = Directory.CreateDirectory(P("tl")).FullName;
        var r = Directory.CreateDirectory(P("tr2")).FullName;
        var data = new byte[3000];
        new Random(2).NextBytes(data);
        File.WriteAllBytes(P("tl", "f.bin"), data);
        var (w, vm, d) = Open(l, r);
        CursorTo(w, vm.Left, "f.bin");

        d.Choices.Enqueue(_ => 0); // split
        d.Prompts.Enqueue("1K");
        Press(w, Key.U, RawInputModifiers.Control | RawInputModifiers.Shift);
        WaitUntil(() => File.Exists(P("tr2", "f.bin.crc")) && vm.Right.Rows.Any(x => x.Item.Name.Display == "f.bin.crc"));
        Assert.Equal(3, Directory.GetFiles(r, "f.bin.0*").Length);

        Press(w, Key.Tab);
        CursorTo(w, vm.Right, "f.bin.001");
        d.Choices.Enqueue(_ => 1); // merge into the other panel (the left one)
        File.Move(P("tl", "f.bin"), P("tl", "orig.bin"));
        Press(w, Key.U, RawInputModifiers.Control | RawInputModifiers.Shift);
        WaitUntil(() => File.Exists(P("tl", "f.bin")));
        Assert.Equal(data, File.ReadAllBytes(P("tl", "f.bin")));

        d.Choices.Enqueue(_ => 2); // checksum of the cursor file
        d.Choices.Enqueue(_ => 2); // SHA-256
        d.Prompts.Enqueue("f.sha256");
        CursorTo(w, vm.Right, "f.bin.002");
        Press(w, Key.U, RawInputModifiers.Control | RawInputModifiers.Shift);
        WaitUntil(() => File.Exists(P("tr2", "f.sha256")) && vm.Right.Rows.Any(x => x.Item.Name.Display == "f.sha256"));
        CursorTo(w, vm.Right, "f.sha256");
        d.Choices.Enqueue(_ => 3); // verify
        d.Choices.Enqueue(_ => 0); // the result list
        Press(w, Key.U, RawInputModifiers.Control | RawInputModifiers.Shift);
        WaitUntil(() => d.ChoiceLists.Count > 0 && d.ChoiceLists[^1].Any(i => i.StartsWith("✓", StringComparison.Ordinal)));
        Assert.Equal(["✓ f.bin.002"], d.ChoiceLists[^1]);
        w.Close();
    }

    [AvaloniaFact, Requirement("F09")]
    public void Clipboard_copy_paste_names_and_comments()
    {
        var l = Directory.CreateDirectory(P("cbl")).FullName;
        var r = Directory.CreateDirectory(P("cbr")).FullName;
        File.WriteAllText(P("cbl", "one.txt"), "1");
        var (w, vm, d) = Open(l, r);
        var clipboard = (FakeClipboard)vm.Clipboard!;
        CursorTo(w, vm.Left, "one.txt");
        Press(w, Key.X, RawInputModifiers.Control);
        Assert.True(clipboard.Cut);
        Press(w, Key.Tab);
        var report = PressAndFinish(w, vm, Key.V, RawInputModifiers.Control);
        Assert.Empty(report.Failures);
        Assert.True(File.Exists(P("cbr", "one.txt")));
        Assert.False(File.Exists(P("cbl", "one.txt"))); // a cut moves
        Assert.Empty(clipboard.Files);

        CursorTo(w, vm.Right, "one.txt");
        Press(w, Key.P, RawInputModifiers.Alt | RawInputModifiers.Shift);
        WaitUntil(() => clipboard.Text == P("cbr", "one.txt"));

        d.Prompts.Enqueue("Fontos fájl");
        Press(w, Key.Z, RawInputModifiers.Control);
        WaitUntil(() => File.Exists(P("cbr", "descript.ion")));
        Assert.Equal("one.txt Fontos fájl\r\n", File.ReadAllText(P("cbr", "descript.ion")));
        d.Prompts.Enqueue("");
        Press(w, Key.Z, RawInputModifiers.Control);
        WaitUntil(() => !File.Exists(P("cbr", "descript.ion")));
        w.Close();
    }

    [AvaloniaFact, Requirement("P10")]
    public void External_command_output_and_file_lists_become_panels()
    {
        var dir = Directory.CreateDirectory(P("pz")).FullName;
        Directory.CreateDirectory(P("pz", "sub"));
        File.WriteAllText(P("pz", "sub", "a b.orig"), "");
        File.WriteAllText(P("pz", "c.orig"), "");
        File.WriteAllText(P("pz", "keep.txt"), "");
        var (w, vm, d) = Open(dir, dir);
        d.Choices.Enqueue(_ => 10);
        d.Prompts.Enqueue("find . -name '*.orig' -print0");
        Press(w, Key.U, RawInputModifiers.Control | RawInputModifiers.Shift);
        WaitUntil(() => vm.Left.Location.Provider == ResultListProvider.ProviderKey && !vm.Left.Model.IsLoading);
        Assert.Equal(["c.orig", "sub∕a b.orig"], Names(vm.Left).Order());

        File.WriteAllText(P("list.txt"), $"{P("pz", "keep.txt")}\nmissing.txt\n");
        d.Choices.Enqueue(_ => 9);
        d.Prompts.Enqueue(P("list.txt"));
        Press(w, Key.U, RawInputModifiers.Control | RawInputModifiers.Shift);
        WaitUntil(() => Names(vm.Left).SequenceEqual(["pz∕keep.txt"]));
        w.Close();
    }

    [AvaloniaFact, Requirement("F10")]
    public void Dropped_files_are_copied_moved_or_linked()
    {
        var l = Directory.CreateDirectory(P("dl")).FullName;
        var r = Directory.CreateDirectory(P("dr")).FullName;
        File.WriteAllText(P("dl", "c.txt"), "c");
        File.WriteAllText(P("dl", "m.txt"), "m");
        File.WriteAllText(P("dl", "k.txt"), "k");
        var (w, vm, _) = Open(l, r);
        OperationReport? report = null;
        vm.OperationFinished += x => report = x;
        vm.DropFiles(vm.Right, [Location.LocalFromPath(P("dl", "c.txt"))], DropAction.Copy);
        WaitUntil(() => report != null);
        report = null;
        vm.DropFiles(vm.Right, [Location.LocalFromPath(P("dl", "m.txt"))], DropAction.Move);
        WaitUntil(() => report != null);
        vm.DropFiles(vm.Right, [Location.LocalFromPath(P("dl", "k.txt"))], DropAction.Link);
        WaitUntil(() => File.Exists(P("dr", "k.txt")));
        Assert.True(File.Exists(P("dl", "c.txt")) && File.Exists(P("dr", "c.txt")));
        Assert.False(File.Exists(P("dl", "m.txt")));
        Assert.Equal("../dl/k.txt", new FileInfo(P("dr", "k.txt")).LinkTarget);
        Assert.True(vm.Right.IsActive);
        w.Close();
    }

    [AvaloniaFact, Requirement("V05")]
    public void Tool_windows_open_from_the_command_line_and_render()
    {
        var dir = Directory.CreateDirectory(P("cli")).FullName;
        File.WriteAllText(P("cli", "a.txt"), "a\nb\n");
        File.WriteAllText(P("cli", "b.txt"), "a\nc\n");
        var view = StartupOptions.Parse(["--view", P("cli", "a.txt")]);
        Assert.Equal(StartupTool.View, view.Tool);
        Assert.Throws<ArgumentException>(() => StartupOptions.Parse(["--diff", "x"]));
        foreach (var options in new[] { view, StartupOptions.Parse(["--edit", P("cli", "a.txt")]), StartupOptions.Parse(["--diff", P("cli", "a.txt"), P("cli", "b.txt")]) })
        {
            var window = App.ToolWindow(options);
            window.Show();
            Dispatcher.UIThread.RunJobs();
            WaitUntil(() => window.DataContext switch
            {
                ViewerViewModel v => v.Lines.Count > 0,
                EditorViewModel e => e.Current != null,
                DiffViewModel d => d.Left != null,
                _ => true,
            });
            window.Close();
        }
    }
}
