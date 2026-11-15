using System.Diagnostics;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using RavenCommander.Core;
using RavenCommander.Core.Locations;
using RavenCommander.Core.Providers;
using RavenCommander.Desktop.ViewModels;
using RavenCommander.Desktop.Views;
using RavenCommander.Linux.FileSystem;

namespace RavenCommander.Desktop.Tests;

public sealed class MainWindowTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("rc-ui-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private string MakeDir(params string[] parts)
    {
        var path = Path.Combine([_root, .. parts]);
        Directory.CreateDirectory(path);
        return path;
    }

    private static (MainWindow Window, MainViewModel Vm) Open(string left, string right)
    {
        var providers = new ProviderRegistry();
        providers.Register(new LocalFileSystemProvider());
        var start = new StartupOptions(Location.LocalFromPath(left), Location.LocalFromPath(right));
        var vm = new MainViewModel(providers, a => Dispatcher.UIThread.Post(a), start);
        _ = vm.Left.NavigateAsync(start.Left);
        _ = vm.Right.NavigateAsync(start.Right);
        var window = new MainWindow { DataContext = vm };
        window.Show();
        WaitUntil(() => !vm.Left.Model.IsLoading && !vm.Right.Model.IsLoading && vm.Left.Rows.Count > 0);
        return (window, vm);
    }

    /// <summary>Pumps the UI dispatcher until the condition holds; returns the longest single pump.</summary>
    private static TimeSpan WaitUntil(Func<bool> condition, int timeoutMs = 20000)
    {
        var sw = Stopwatch.StartNew();
        var longest = TimeSpan.Zero;
        while (!condition())
        {
            if (sw.ElapsedMilliseconds > timeoutMs)
                throw new TimeoutException("Condition not reached.");
            var pump = Stopwatch.StartNew();
            Dispatcher.UIThread.RunJobs();
            if (pump.Elapsed > longest)
                longest = pump.Elapsed;
            Thread.Sleep(5);
        }
        Dispatcher.UIThread.RunJobs();
        return longest;
    }

    private static void Press(MainWindow w, Key key, RawInputModifiers mods = RawInputModifiers.None)
    {
        w.KeyPress(key, mods, PhysicalKey.None, null);
        w.KeyRelease(key, mods, PhysicalKey.None, null);
        Dispatcher.UIThread.RunJobs();
    }

    [AvaloniaFact, Requirement("M0"), Requirement("P01")]
    public void Starts_with_two_locations_and_Tab_switches_the_active_panel()
    {
        var left = MakeDir("left");
        var right = MakeDir("right");
        var (w, vm) = Open(left, right);
        Assert.Equal(left, vm.Left.Location.DisplayPath);
        Assert.Equal(right, vm.Right.Location.DisplayPath);
        Assert.True(vm.Left.IsActive);

        Press(w, Key.Tab);
        Assert.True(vm.Right.IsActive);
        Assert.False(vm.Left.IsActive);
        Press(w, Key.Tab);
        Assert.True(vm.Left.IsActive);
        w.Close();
    }

    [AvaloniaFact, Requirement("M0"), Requirement("P02")]
    public void Enter_enters_a_directory_and_Backspace_returns_with_the_cursor_on_it()
    {
        var left = MakeDir("l");
        MakeDir("l", "alpha");
        MakeDir("l", "beta", "inside");
        var (w, vm) = Open(left, left);
        var panel = vm.Left;
        Assert.Equal(["..", "alpha", "beta"], panel.Rows.Select(r => r.Item.Name.Display));

        Press(w, Key.Down);
        Press(w, Key.Down);
        Assert.Equal("beta", panel.Model.CurrentItem?.Name.Display);
        Press(w, Key.Enter);
        WaitUntil(() => panel.Location.DisplayPath.EndsWith("/beta", StringComparison.Ordinal) && !panel.Model.IsLoading);
        Assert.Equal(["..", "inside"], panel.Rows.Select(r => r.Item.Name.Display));

        Press(w, Key.Back);
        WaitUntil(() => panel.Location.DisplayPath == left && !panel.Model.IsLoading);
        Assert.Equal("beta", panel.Model.CurrentItem?.Name.Display);
        w.Close();
    }

    [AvaloniaFact, Requirement("P07")]
    public void Insert_marks_without_moving_the_operation_to_the_cursor()
    {
        var left = MakeDir("m");
        File.WriteAllText(Path.Combine(left, "a"), "1");
        File.WriteAllText(Path.Combine(left, "b"), "22");
        var (w, vm) = Open(left, left);
        Press(w, Key.Down);   // a
        Press(w, Key.Insert); // mark a, cursor → b
        Assert.Equal("b", vm.Left.Model.CurrentItem?.Name.Display);
        Assert.True(vm.Left.Rows.Single(r => r.Item.Name.Display == "a").IsMarked);
        Assert.Equal(["a"], vm.Left.Model.GetOperationSources().Select(s => s.Name.Display));
        Assert.Contains("marked: 1", vm.Left.StatusText);
        w.Close();
    }

    [AvaloniaFact, Requirement("M0")]
    public void Ui_thread_stays_responsive_while_a_large_directory_loads()
    {
        var big = MakeDir("big");
        for (var i = 0; i < 30000; i++)
            File.WriteAllText(Path.Combine(big, $"file{i:D6}.txt"), "");
        var small = MakeDir("small");
        var (w, vm) = Open(small, small);

        _ = vm.Left.NavigateAsync(Location.LocalFromPath(big));
        var longest = WaitUntil(() => !vm.Left.Model.IsLoading && vm.Left.Rows.Count == 30001);

        // listing runs off the UI thread; only applying the finished list touches it
        Assert.True(longest < TimeSpan.FromMilliseconds(750), $"UI thread blocked for {longest.TotalMilliseconds:F0} ms");
        w.Close();
    }
}
