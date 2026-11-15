using System.IO.Compression;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using RavenCommander.Archives;
using RavenCommander.Core;
using RavenCommander.Core.Locations;
using RavenCommander.Core.Sync;
using RavenCommander.Desktop.ViewModels;
using RavenCommander.Network;
using Location = RavenCommander.Core.Locations.Location;

namespace RavenCommander.Desktop.Tests;

public sealed partial class FileOperationWorkflowTests
{
    [AvaloniaFact, Requirement("A01"), Requirement("A02"), Requirement("A03")]
    public void Archives_open_with_enter_and_pack_unpack_test_from_the_keyboard()
    {
        var l = Directory.CreateDirectory(P("al")).FullName;
        var r = Directory.CreateDirectory(P("ar")).FullName;
        Directory.CreateDirectory(P("al", "docs"));
        File.WriteAllText(P("al", "docs", "readme.txt"), "olvass el");
        File.WriteAllText(P("al", "note.txt"), "jegyzet");
        var (w, vm, d) = Open(l, r);

        // Alt+F5: zip of the marked items into the right panel
        vm.Left.Model.Select([FileName.FromString("docs"), FileName.FromString("note.txt")]);
        d.Choices.Enqueue(_ => 0); // ZIP
        d.Choices.Enqueue(_ => 0); // normal compression
        d.Prompts.Enqueue("pack.zip");
        Press(w, Key.F5, RawInputModifiers.Alt);
        WaitUntil(() => File.Exists(P("ar", "pack.zip")) && vm.Right.Rows.Any(x => x.Item.Name.Display == "pack.zip"));
        using (var zip = ZipFile.OpenRead(P("ar", "pack.zip")))
            Assert.Contains(zip.Entries, e => e.FullName == "docs/readme.txt");

        // Enter opens it; ".." leads back with the cursor on the archive
        Press(w, Key.Tab);
        CursorTo(w, vm.Right, "pack.zip");
        Press(w, Key.Enter);
        WaitUntil(() => vm.Right.Location.Provider == ArchiveProvider.ProviderKey && !vm.Right.Model.IsLoading);
        Assert.Equal(["docs", "note.txt"], Names(vm.Right));
        Assert.Equal("..", vm.Right.Rows[0].Item.Name.Display);

        // F5 out of the archive into the left panel
        CursorTo(w, vm.Right, "note.txt");
        d.Prompts.Enqueue(P("al", "out") + "/");
        Directory.CreateDirectory(P("al", "out"));
        var report = PressAndFinish(w, vm, Key.F5);
        Assert.Empty(report.Failures);
        Assert.Equal("jegyzet", File.ReadAllText(P("al", "out", "note.txt")));

        Press(w, Key.Back);
        WaitUntil(() => vm.Right.Location.DisplayPath == r && !vm.Right.Model.IsLoading);
        Assert.Equal("pack.zip", vm.Right.Model.CurrentItem?.Name.Display);

        // Alt+Shift+F9 tests it, Alt+F9 unpacks it into its own directory on the left
        Press(w, Key.F9, RawInputModifiers.Alt | RawInputModifiers.Shift);
        WaitUntil(() => vm.Jobs.Items.Count == 0);
        d.OptionPrompts.Enqueue((l, true));
        Press(w, Key.F9, RawInputModifiers.Alt);
        WaitUntil(() => File.Exists(P("al", "pack", "docs", "readme.txt")));
        Assert.Equal("olvass el", File.ReadAllText(P("al", "pack", "docs", "readme.txt")));
        w.Close();
    }

    [AvaloniaFact, Requirement("N01"), Requirement("N02")]
    public void Connection_addresses_are_parsed_into_profiles()
    {
        var sftp = MainViewModel.ParseProfile("sftp://anna@example.org:2222/srv/www")!;
        Assert.Equal(RemoteProtocol.Sftp, sftp.Protocol);
        Assert.Equal("anna", sftp.User);
        Assert.Equal(2222, sftp.EffectivePort);
        Assert.Equal("/srv/www", sftp.InitialPath);
        Assert.Equal("sftp://anna@example.org:2222", sftp.Root);
        var ftps = MainViewModel.ParseProfile("ftps://example.org/")!;
        Assert.Equal(RemoteProtocol.FtpsExplicit, ftps.Protocol);
        Assert.Equal("anonymous", ftps.User);
        Assert.Equal(21, ftps.EffectivePort);
        Assert.Null(MainViewModel.ParseProfile("http://example.org"));
        Assert.Null(MainViewModel.ParseProfile("nonsense"));
    }

    [AvaloniaFact, Requirement("S06")]
    public void Sync_window_plans_edits_and_runs()
    {
        var l = Directory.CreateDirectory(P("sl")).FullName;
        var r = Directory.CreateDirectory(P("sr")).FullName;
        File.WriteAllText(P("sl", "a.txt"), "left");
        File.WriteAllText(P("sr", "b.txt"), "right");
        File.WriteAllText(P("sl", "keep.txt"), "x");
        var (w, vm, _) = Open(l, r);
        Press(w, Key.Y, RawInputModifiers.Control | RawInputModifiers.Shift);
        var sync = WindowsOf(vm).Last<SyncViewModel>();
        Run(sync.CompareAsync);
        Assert.Equal(["a.txt", "b.txt", "keep.txt"], sync.Rows.Select(x => x.Path));
        sync.Rows.Single(x => x.Path == "keep.txt").ActionIndex = (int)SyncAction.Skip; // the user leaves one out
        var result = Run(sync.RunAsync);
        Assert.NotNull(result);
        Assert.Equal(2, result.Done.Count);
        Assert.Equal("left", File.ReadAllText(P("sr", "a.txt")));
        Assert.Equal("right", File.ReadAllText(P("sl", "b.txt")));
        Assert.False(File.Exists(P("sr", "keep.txt")));

        sync.SaveProfile("napi");
        Assert.Contains("napi", sync.ProfileNames);
        sync.DirectionIndex = 2;
        sync.LoadProfile("napi");
        Assert.Equal(0, sync.DirectionIndex);

        var window = new Views.SyncWindow { DataContext = sync };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        window.Close();
        w.Close();
    }
}
