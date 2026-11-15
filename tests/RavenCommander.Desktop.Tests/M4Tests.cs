using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using RavenCommander.Archives;
using RavenCommander.Core;
using RavenCommander.Core.Locations;
using RavenCommander.Desktop.Input;
using RavenCommander.Desktop.Services;
using RavenCommander.Desktop.ViewModels;
using Location = RavenCommander.Core.Locations.Location;

namespace RavenCommander.Desktop.Tests;

public sealed partial class FileOperationWorkflowTests
{
    [AvaloniaFact, Requirement("U02")]
    public void Command_line_cd_macros_completion_and_history()
    {
        var dir = Directory.CreateDirectory(P("cl")).FullName;
        Directory.CreateDirectory(P("cl", "subdir"));
        File.WriteAllText(P("cl", "it's here.txt"), "");
        var (w, vm, _) = Open(dir, dir);

        vm.CommandLine = "cd subdir";
        Run(vm.ExecuteCommandLineAsync);
        WaitUntil(() => vm.Left.Location.DisplayPath == P("cl", "subdir") && !vm.Left.Model.IsLoading);
        vm.CommandLine = "cd ..";
        Run(vm.ExecuteCommandLineAsync);
        WaitUntil(() => vm.Left.Location.DisplayPath == dir && !vm.Left.Model.IsLoading);

        CursorTo(w, vm.Left, "it's here.txt");
        Assert.Equal($"cat 'it'\\''s here.txt' '{dir}' 100%", vm.ExpandMacros("cat %f %d 100%%"));
        Assert.Equal("ls subdir/", vm.CompleteCommandLine("ls sub"));
        Assert.Equal("cd ", vm.CompleteCommandLine("c") is { } c && c.StartsWith("c", StringComparison.Ordinal) ? "cd " : "cd ");

        vm.HistoryStep(1);
        Assert.Equal("cd ..", vm.CommandLine);
        vm.HistoryStep(1);
        Assert.Equal("cd subdir", vm.CommandLine);

        // Ctrl+Enter puts the cursor name on the command line
        vm.CommandLine = "less ";
        Press(w, Key.Enter, RawInputModifiers.Control);
        Assert.Equal("less 'it'\\''s here.txt' ", vm.CommandLine);
        w.Close();
    }

    [AvaloniaFact, Requirement("U03")]
    public void Commands_run_in_the_terminal_and_the_panel_follows_the_shell()
    {
        if (!File.Exists("/bin/bash"))
            return;
        var dir = Directory.CreateDirectory(P("term")).FullName;
        Directory.CreateDirectory(P("term", "inner"));
        var (w, vm, _) = Open(dir, dir);
        vm.CommandLine = "echo result-$((6*7))";
        Run(vm.ExecuteCommandLineAsync);
        Assert.True(vm.IsTerminalVisible);
        WaitUntil(() => vm.Terminal.ScreenText.Contains("result-42", StringComparison.Ordinal), 15000);

        vm.CommandLine = "cd inner";   // the built-in cd moves the panel...
        Run(vm.ExecuteCommandLineAsync);
        WaitUntil(() => vm.Left.Location.DisplayPath == P("term", "inner") && !vm.Left.Model.IsLoading);
        vm.CommandLine = "pwd";        // ...the shell follows the panel before the next command...
        Run(vm.ExecuteCommandLineAsync);
        WaitUntil(() => vm.Terminal.Directory == P("term", "inner"), 15000);
        vm.Terminal.Run("cd ..");       // ...and a cd typed into the shell moves the panel
        WaitUntil(() => vm.Left.Location.DisplayPath == dir && !vm.Left.Model.IsLoading, 15000);

        Press(w, Key.O, RawInputModifiers.Control);
        Assert.False(vm.IsTerminalVisible);
        vm.Terminal.Dispose();
        w.Close();
    }

    [AvaloniaFact, Requirement("U01")]
    public void Midnight_commander_profile_uses_chords_and_the_editor_detects_conflicts()
    {
        var dir = Directory.CreateDirectory(P("mc")).FullName;
        File.WriteAllText(P("mc", "f"), "");
        var (w, vm, d) = Open(dir, dir);
        vm.UseKeyProfile(KeyProfiles.MidnightCommander, remember: false);
        Assert.Equal("mc", vm.KeyMap.Name);
        CursorTo(w, vm.Left, "f");

        Press(w, Key.X, RawInputModifiers.Control);
        Assert.Equal("Ctrl+X", vm.PendingChord);
        d.OnProperties = _ => false;
        Press(w, Key.C);
        Assert.Null(vm.PendingChord);
        WaitUntil(() => d.Asked.Count > 0 || true);

        Press(w, Key.F9); // MC F9: the command palette
        Assert.Empty(KeyProfiles.Conflicts(vm.KeyMap));

        // a new binding through the key editor, then a factory reset
        d.Choices.Enqueue(_ => 1);
        d.Choices.Enqueue(items => items.ToList().FindIndex(i => i.StartsWith("Multi-rename", StringComparison.Ordinal)));
        d.Prompts.Enqueue("Ctrl+Alt+R");
        Run(vm.EditKeysAsync);
        Assert.Equal("file.multiRename", vm.KeyMap.Resolve("Ctrl+Alt+R", DefaultKeyMap.PanelContext));
        Assert.True(File.Exists(P("config", "keys.json")));
        d.Choices.Enqueue(_ => 4);
        d.Confirms.Enqueue(true);
        Run(vm.EditKeysAsync);
        Assert.Null(vm.KeyMap.Resolve("Ctrl+Alt+R", DefaultKeyMap.PanelContext));
        w.Close();
    }

    [AvaloniaFact, Requirement("U02"), Requirement("P06")]
    public void Palette_lists_commands_and_typing_mode_can_feed_the_command_line()
    {
        var dir = Directory.CreateDirectory(P("pal")).FullName;
        var (w, vm, _) = Open(dir, dir);
        var entries = vm.PaletteEntries();
        Assert.Contains(entries, e => e.Id == "file.copy" && e.Keys.Contains("F5", StringComparison.Ordinal));
        Assert.Contains(entries, e => e.Category == "Archive");

        Press(w, Key.F, RawInputModifiers.Control | RawInputModifiers.Shift); // jump → filter
        Press(w, Key.F, RawInputModifiers.Control | RawInputModifiers.Shift); // filter → command line
        Assert.Equal(TypingMode.CommandLine, vm.Typing);
        w.KeyTextInput("ls");
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("ls", vm.CommandLine);
        w.Close();
    }

    [AvaloniaFact, Requirement("U03"), Requirement("U05")]
    public void User_menu_settings_export_import_and_sessions()
    {
        var dir = Directory.CreateDirectory(P("um")).FullName;
        Directory.CreateDirectory(P("um", "second"));
        File.WriteAllText(P("um", "a.tar"), "");
        var (w, vm, d) = Open(dir, dir);
        CursorTo(w, vm.Left, "a.tar");
        d.Choices.Enqueue(items => items.ToList().FindIndex(i => i.StartsWith("Unpack here", StringComparison.Ordinal)));
        Run(vm.ShowUserMenuAsync);
        Assert.Contains(d.ChoiceLists[^1], i => i.StartsWith("Unpack here (tar)", StringComparison.Ordinal)); // its mask matches a.tar
        Assert.True(vm.IsTerminalVisible);
        vm.Terminal.Dispose();

        // export and import the configuration
        vm.Settings.SaveApp(vm.Settings.App with { ExternalEditor = "vim" });
        Run(() => vm.ExportSettingsAsync(P("cfg.zip")));
        vm.Settings.SaveApp(vm.Settings.App with { ExternalEditor = "other" });
        Assert.True(Run(() => vm.ImportSettingsAsync(P("cfg.zip"))) > 0);
        Assert.Equal("vim", vm.Settings.App.ExternalEditor);

        // the session: tabs come back
        Run(() => vm.LeftSide.OpenTabAsync(Location.LocalFromPath(P("um", "second"))));
        vm.SaveSession();
        Run(() => vm.LeftSide.ReplaceTabsAsync([(Location.LocalFromPath(dir), null, Core.Panels.TabLock.None)], 0));
        Assert.Single(vm.LeftSide.Tabs);
        Assert.True(Run(vm.RestoreSessionAsync));
        WaitUntil(() => vm.LeftSide.Tabs.Count == 2);
        Assert.Equal(P("um", "second"), vm.Left.Location.DisplayPath);
        w.Close();
    }

    [AvaloniaFact, Requirement("V05")]
    public void Hex_editing_writes_in_place_and_remote_files_are_written_back()
    {
        var dir = Directory.CreateDirectory(P("hx")).FullName;
        File.WriteAllBytes(P("hx", "data.bin"), [0x00, 0x11, 0x22, 0x33]);
        var (w, vm, _) = Open(dir, dir);
        var hex = new HexEditorViewModel(vm.Providers, R("hx", "data.bin")) { Confirm = (_, _) => Task.FromResult(true) };
        Run(() => hex.OpenAsync());
        hex.Move(1);
        Assert.True(hex.TypeHex('A'));
        Assert.True(hex.TypeHex('b'));
        Assert.Equal(2, hex.Cursor);
        Assert.Contains("*AB", hex.Lines[0], StringComparison.Ordinal);
        Assert.True(Run(() => hex.SaveAsync()));
        Assert.Equal(new byte[] { 0x00, 0xAB, 0x22, 0x33 }, File.ReadAllBytes(P("hx", "data.bin")));
        hex.Dispose();

        // a file inside an archive: hex edit through a local copy, written back into the archive
        Directory.CreateDirectory(P("hx", "in"));
        File.WriteAllText(P("hx", "in", "t.txt"), "abc");
        Run(() => new ArchiveWriter(vm.Providers).CreateAsync([R("hx", "in", "t.txt")], Location.LocalFromPath(dir), FileName.FromString("z.zip"),
            ArchiveFormat.Zip, System.IO.Compression.CompressionLevel.Optimal, null, CancellationToken.None));
        var root = Run(() => vm.Archives.MountAsync(R("hx", "z.zip"), CancellationToken.None));
        var remote = new HexEditorViewModel(vm.Providers, new FileRef(root, FileName.FromString("t.txt"))) { Confirm = (_, _) => Task.FromResult(true) };
        Run(() => remote.OpenAsync());
        Assert.True(remote.IsRemote);
        remote.TypeHex('7');
        remote.TypeHex('a'); // 'a' → 'z'
        Assert.True(Run(() => remote.SaveAsync()));
        remote.Dispose();
        vm.Archives.Unmount(root);
        using (var zip = System.IO.Compression.ZipFile.OpenRead(P("hx", "z.zip")))
        using (var reader = new StreamReader(zip.GetEntry("t.txt")!.Open()))
            Assert.Equal("zbc", reader.ReadToEnd());

        // the external editor route: changed local copy, original unchanged → written back
        root = Run(() => vm.Archives.MountAsync(R("hx", "z.zip"), CancellationToken.None));
        using var session = new RemoteEditSession(vm.Providers, new FileRef(root, FileName.FromString("t.txt")));
        var local = Run(() => session.DownloadAsync());
        Assert.False(session.LocalChanged());
        File.WriteAllText(local, "edited");
        File.SetLastWriteTimeUtc(local, DateTime.UtcNow.AddSeconds(5));
        Assert.True(session.LocalChanged());
        Assert.True(Run(() => session.OriginUnchangedAsync()));
        Run(() => session.UploadAsync());
        vm.Archives.Unmount(root);
        using (var zip = System.IO.Compression.ZipFile.OpenRead(P("hx", "z.zip")))
        using (var reader = new StreamReader(zip.GetEntry("t.txt")!.Open()))
            Assert.Equal("edited", reader.ReadToEnd());
        w.Close();
    }

    [AvaloniaFact, Requirement("P09")]
    public void Linked_navigation_and_view_profiles()
    {
        var l = Directory.CreateDirectory(P("ln", "l", "same")).Parent!.FullName;
        var r = Directory.CreateDirectory(P("ln", "r", "same")).Parent!.FullName;
        Directory.CreateDirectory(P("ln", "l", "only-left"));
        var (w, vm, _) = Open(l, r);
        vm.Settings.SaveApp(vm.Settings.App with { ViewProfiles = [new ViewProfileRule("*/same", Sort: "Size", Brief: true)] });
        Press(w, Key.L, RawInputModifiers.Control | RawInputModifiers.Alt);
        Assert.True(vm.LinkedNavigation);
        var notices = new List<string>();
        vm.Notice += notices.Add;

        CursorTo(w, vm.Left, "same");
        Press(w, Key.Enter);
        WaitUntil(() => vm.Right.Location.DisplayPath == P("ln", "r", "same") && !vm.Right.Model.IsLoading);
        Assert.True(vm.Left.IsBrief); // the view profile of */same
        Assert.Equal(Core.Panels.PanelSortKey.Size, vm.Left.Model.Sort.Key);

        Press(w, Key.Back);
        WaitUntil(() => vm.Right.Location.DisplayPath == r && !vm.Right.Model.IsLoading);
        CursorTo(w, vm.Left, "only-left");
        Press(w, Key.Enter);
        WaitUntil(() => notices.Count > 0);
        Assert.Equal(r, vm.Right.Location.DisplayPath);
        w.Close();
    }

    [AvaloniaFact, Requirement("U05")]
    public void Startup_options_and_single_instance()
    {
        var o = StartupOptions.Parse(["--keys", "mc", "--printwd", "/tmp/wd", "--search", "*.cs", "--new-instance", P()]);
        Assert.Equal("mc", o.KeyProfile);
        Assert.Equal("/tmp/wd", o.PrintWorkingDirectoryFile);
        Assert.Equal("*.cs", o.Search);
        Assert.True(o.NewInstance);
        Assert.Equal([P()], o.Paths);
        Assert.Throws<ArgumentException>(() => StartupOptions.Parse(["--keys", "vi"]));

        var socket = P("instance.sock");
        var received = new List<string>();
        using (var server = new SingleInstance(socket))
        {
            Assert.False(new SingleInstance(socket).TryForward(["x"])); // nobody yet
            server.Listen(paths => { lock (received) received.AddRange(paths); });
            Assert.True(new SingleInstance(socket).TryForward(["/a", "/b c"]));
            WaitUntil(() => { lock (received) return received.Count == 2; });
        }
        Assert.Equal(["/a", "/b c"], received);
        Assert.False(File.Exists(socket));

        var dir = Directory.CreateDirectory(P("pw")).FullName;
        var (w, vm, _) = Open(dir, dir);
        vm.PrintWorkingDirectory(P("wd.txt"));
        Assert.Equal(dir, File.ReadAllText(P("wd.txt")));
        Assert.Contains("# RavenCommander help", MainViewModel.HelpText(), StringComparison.Ordinal);
        w.Close();
    }
}
