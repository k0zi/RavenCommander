using System.Diagnostics;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using RavenCommander.Core;
using RavenCommander.Core.Locations;
using RavenCommander.Core.Operations;
using RavenCommander.Core.Providers;
using RavenCommander.Desktop.Services;
using RavenCommander.Desktop.ViewModels;
using RavenCommander.Desktop.Views;
using RavenCommander.Linux.FileSystem;

namespace RavenCommander.Desktop.Tests;

/// <summary>Scripted dialog answers; records the prompts it was shown.</summary>
internal sealed class FakeDialogs : IDialogService
{
    public Queue<string?> Prompts { get; } = new();
    public Queue<bool> Confirms { get; } = new();
    public Queue<ConflictDecision> ConflictAnswers { get; } = new();
    public List<string> Asked { get; } = [];
    public List<ConflictInfo> Conflicts { get; } = [];

    public Task<string?> PromptAsync(string title, string message, string initial, int? selectLength = null)
    {
        Asked.Add($"{title}|{initial}");
        return Task.FromResult(Prompts.Dequeue());
    }

    public Task<bool> ConfirmAsync(string title, string message)
    {
        Asked.Add(title);
        return Task.FromResult(Confirms.Dequeue());
    }

    public Queue<(string Text, bool Option)?> OptionPrompts { get; } = new();
    public Queue<Func<IReadOnlyList<string>, int?>> Choices { get; } = new();
    public Func<PropertiesViewModel, bool>? OnProperties { get; set; }
    public List<IReadOnlyList<string>> ChoiceLists { get; } = [];

    public Task<(string Text, bool Option)?> PromptWithOptionAsync(string title, string message, string initial, string option, bool optionValue)
    {
        Asked.Add($"{title}|{initial}");
        return Task.FromResult(OptionPrompts.Dequeue());
    }

    public Queue<(string, bool)?> Passwords { get; } = new();

    public Task<(string Text, bool Option)?> PasswordAsync(string title, string message, string? option = null)
    {
        Asked.Add(title);
        return Task.FromResult(Passwords.Count > 0 ? Passwords.Dequeue() : null);
    }

    public Task<int?> ChooseAsync(string title, string message, IReadOnlyList<string> items, int selectedIndex = 0)
    {
        Asked.Add(title);
        ChoiceLists.Add(items);
        return Task.FromResult(Choices.Dequeue()(items));
    }

    public Task<bool> EditPropertiesAsync(PropertiesViewModel properties) =>
        Task.FromResult(OnProperties?.Invoke(properties) ?? false);

    public Task<ConflictDecision> ResolveConflictAsync(ConflictInfo conflict)
    {
        Conflicts.Add(conflict);
        return Task.FromResult(ConflictAnswers.Dequeue());
    }

    public Task<ErrorChoice> ResolveErrorAsync(FileRef item, FileSystemException error) => Task.FromResult(ErrorChoice.Skip);

    public Task<TrashFallbackDecision> TrashUnavailableAsync(FileRef item, FileSystemException error) =>
        Task.FromResult(new TrashFallbackDecision(false));
}

/// <summary>Records the tool windows instead of opening them.</summary>
internal sealed class FakeWindows : IWindowService
{
    public List<object> Shown { get; } = [];
    public void ShowSearch(SearchViewModel search) => Shown.Add(search);
    public void ShowViewer(ViewerViewModel viewer) => Shown.Add(viewer);
    public void ShowEditor(EditorViewModel editor) => Shown.Add(editor);
    public void ShowDiff(DiffViewModel diff) => Shown.Add(diff);
    public void ShowMultiRename(MultiRenameViewModel rename) => Shown.Add(rename);
    public void ShowSync(SyncViewModel sync) => Shown.Add(sync);
    public void ShowHexEditor(HexEditorViewModel hex) => Shown.Add(hex);
    public void ShowHelp(string topic) => Shown.Add("help:" + topic);
    public T Last<T>() => Shown.OfType<T>().Last();
}

internal sealed class FakeClipboard : IClipboardService
{
    public IReadOnlyList<Location> Files { get; private set; } = [];
    public bool Cut { get; private set; }
    public string? Text { get; private set; }

    public Task SetFilesAsync(IReadOnlyList<Location> files, bool cut)
    {
        (Files, Cut) = (files, cut);
        return Task.CompletedTask;
    }

    public Task<(IReadOnlyList<Location> Files, bool Cut)> GetFilesAsync() => Task.FromResult((Files, Cut));

    public Task<string?> GetTextAsync() => Task.FromResult(Text);

    public Task SetTextAsync(string text)
    {
        Text = text;
        if (text.Length == 0)
            Files = [];
        return Task.CompletedTask;
    }
}

public sealed partial class FileOperationWorkflowTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("rc-flow-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private string P(params string[] parts) => Path.Combine([_root, .. parts]);

    internal (MainWindow Window, MainViewModel Vm, FakeDialogs Dialogs) Open(string left, string right, Action<FakeDialogs>? setup = null)
    {
        var providers = new ProviderRegistry();
        var local = new LocalFileSystemProvider();
        providers.Register(local);
        var start = new StartupOptions(Location.LocalFromPath(left), Location.LocalFromPath(right));
        var vm = new MainViewModel(providers, a => Dispatcher.UIThread.Post(a), start, new FreeDesktopTrash(local, P("Trash")),
            new SettingsStore(P("config")), new JobJournal(P("state", "jobs")));
        var dialogs = new FakeDialogs();
        setup?.Invoke(dialogs);
        vm.Dialogs = dialogs;
        vm.Windows = new FakeWindows();
        vm.Clipboard = new FakeClipboard();
        _ = vm.Left.NavigateAsync(start.Left);
        _ = vm.Right.NavigateAsync(start.Right);
        var window = new MainWindow { DataContext = vm };
        window.Show();
        WaitUntil(() => !vm.Left.Model.IsLoading && !vm.Right.Model.IsLoading && vm.Left.Rows.Count > 0);
        return (window, vm, dialogs);
    }

    private static void WaitUntil(Func<bool> condition, int timeoutMs = 20000)
    {
        var sw = Stopwatch.StartNew();
        while (!condition())
        {
            if (sw.ElapsedMilliseconds > timeoutMs)
                throw new TimeoutException("Condition not reached.");
            Dispatcher.UIThread.RunJobs();
            Thread.Sleep(5);
        }
        Dispatcher.UIThread.RunJobs();
    }

    private static void Press(MainWindow w, Key key, RawInputModifiers mods = RawInputModifiers.None)
    {
        w.KeyPress(key, mods, PhysicalKey.None, null);
        w.KeyRelease(key, mods, PhysicalKey.None, null);
        Dispatcher.UIThread.RunJobs();
    }

    /// <summary>Runs a key that starts an operation and waits until its panels were refreshed.</summary>
    private static OperationReport PressAndFinish(MainWindow w, MainViewModel vm, Key key, RawInputModifiers mods = RawInputModifiers.None)
    {
        OperationReport? report = null;
        void Done(OperationReport r) => report = r;
        vm.OperationFinished += Done;
        try
        {
            Press(w, key, mods);
            WaitUntil(() => report != null && !vm.Left.Model.IsLoading && !vm.Right.Model.IsLoading);
            return report!;
        }
        finally
        {
            vm.OperationFinished -= Done;
        }
    }

    private static string[] Names(PanelViewModel p) => [.. p.Rows.Where(r => !r.Item.IsParentLink).Select(r => r.Item.Name.Display)];

    private static void CursorTo(MainWindow w, PanelViewModel p, string name)
    {
        p.Model.SetCursorTo(FileName.FromString(name));
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(name, p.Model.CurrentItem?.Name.Display);
    }

    [AvaloniaFact, Requirement("F01"), Requirement("F04"), Requirement("P07"), Requirement("M1")]
    public void Keyboard_workflow_mkdir_mark_copy_move_rename_and_delete()
    {
        var left = Directory.CreateDirectory(P("left")).FullName;
        var right = Directory.CreateDirectory(P("right")).FullName;
        File.WriteAllText(P("left", "a.txt"), "A");
        File.WriteAllText(P("left", "b.txt"), "BB");
        File.WriteAllText(P("left", "c.md"), "C");
        var (w, vm, dialogs) = Open(left, right);

        // F7: nested directory, the cursor lands on it
        dialogs.Prompts.Enqueue("docs/inner");
        Press(w, Key.F7);
        WaitUntil(() => vm.Left.Model.CurrentItem?.Name.Display == "docs");
        Assert.True(Directory.Exists(P("left", "docs", "inner")));

        // Num+ with a mask, then F5 to the other panel's directory (the prompt's default)
        dialogs.Prompts.Enqueue("*.txt");
        Press(w, Key.Add);
        Assert.Equal(["a.txt", "b.txt"], vm.Left.Model.Selection.Select(n => n.Display).Order());
        dialogs.Prompts.Enqueue(right + "/");
        var copied = PressAndFinish(w, vm, Key.F5);
        Assert.Empty(copied.Failures);
        Assert.Equal(["a.txt", "b.txt"], Names(vm.Right));
        Assert.Contains($"Copy|{right}/", dialogs.Asked);
        Assert.Empty(vm.Left.Model.Selection); // processed items lose their mark
        Assert.Equal("BB", File.ReadAllText(P("right", "b.txt")));

        // F5 again: conflict on a.txt, keep both
        CursorTo(w, vm.Left, "a.txt");
        dialogs.Prompts.Enqueue(right + "/");
        dialogs.ConflictAnswers.Enqueue(new ConflictDecision(ConflictChoice.RenameNew));
        PressAndFinish(w, vm, Key.F5);
        Assert.Single(dialogs.Conflicts);
        Assert.Equal(["a (2).txt", "a.txt", "b.txt"], Names(vm.Right));

        // F6: move c.md into the right panel under a new name
        CursorTo(w, vm.Left, "c.md");
        dialogs.Prompts.Enqueue(right + "/moved.md");
        PressAndFinish(w, vm, Key.F6);
        Assert.False(File.Exists(P("left", "c.md")));
        Assert.Equal("C", File.ReadAllText(P("right", "moved.md")));

        // Shift+F6: rename in place, the cursor follows the new name
        CursorTo(w, vm.Left, "b.txt");
        dialogs.Prompts.Enqueue("renamed.txt");
        PressAndFinish(w, vm, Key.F6, RawInputModifiers.Shift);
        Assert.Equal("renamed.txt", vm.Left.Model.CurrentItem?.Name.Display);
        Assert.Contains("Rename|b.txt", dialogs.Asked);

        // F8: to the trash after confirmation; Shift+F8: permanently
        CursorTo(w, vm.Left, "renamed.txt");
        dialogs.Confirms.Enqueue(true);
        PressAndFinish(w, vm, Key.F8);
        Assert.False(File.Exists(P("left", "renamed.txt")));
        Assert.True(File.Exists(P("Trash", "files", "renamed.txt")));
        Assert.Contains("Move to trash", dialogs.Asked);

        CursorTo(w, vm.Left, "docs");
        dialogs.Confirms.Enqueue(true);
        PressAndFinish(w, vm, Key.F8, RawInputModifiers.Shift);
        Assert.False(Directory.Exists(P("left", "docs")));
        Assert.Equal(["a.txt"], Names(vm.Left));

        // declining the confirmation changes nothing
        dialogs.Confirms.Enqueue(false);
        Press(w, Key.Delete);
        Assert.True(File.Exists(P("left", "a.txt")));
        Assert.Empty(vm.Jobs.Items);
        w.Close();
    }

    [AvaloniaFact, Requirement("P05"), Requirement("P02"), Requirement("P01")]
    public void Sort_history_and_swap_keys()
    {
        var left = Directory.CreateDirectory(P("l")).FullName;
        var right = Directory.CreateDirectory(P("r")).FullName;
        Directory.CreateDirectory(P("l", "sub"));
        File.WriteAllText(P("l", "big.txt"), new string('x', 100));
        File.WriteAllText(P("l", "small.txt"), "x");
        var (w, vm, _) = Open(left, right);

        Press(w, Key.F6, RawInputModifiers.Control); // by size
        Assert.Equal(["sub", "small.txt", "big.txt"], Names(vm.Left));
        Assert.Equal("Size ▲", vm.Left.SizeHeader);
        Press(w, Key.F6, RawInputModifiers.Control); // again: descending
        Assert.Equal(["sub", "big.txt", "small.txt"], Names(vm.Left));

        CursorTo(w, vm.Left, "sub");
        Press(w, Key.Enter);
        WaitUntil(() => vm.Left.Location.DisplayPath.EndsWith("/sub", StringComparison.Ordinal) && !vm.Left.Model.IsLoading);
        Press(w, Key.Left, RawInputModifiers.Alt);
        WaitUntil(() => vm.Left.Location.DisplayPath == left && !vm.Left.Model.IsLoading);
        Assert.Equal("sub", vm.Left.Model.CurrentItem?.Name.Display);

        Press(w, Key.U, RawInputModifiers.Control);
        WaitUntil(() => vm.Left.Location.DisplayPath == right && vm.Right.Location.DisplayPath == left
                        && !vm.Left.Model.IsLoading && !vm.Right.Model.IsLoading);
        w.Close();
    }

    [AvaloniaFact, Requirement("F03")]
    public void Job_strip_shows_problems_until_dismissed()
    {
        var left = Directory.CreateDirectory(P("j")).FullName;
        File.WriteAllText(P("j", "f"), "x");
        var (w, vm, dialogs) = Open(left, left);
        CursorTo(w, vm.Left, "f");
        dialogs.Prompts.Enqueue(left + "/"); // copy onto itself: fails, the job stays visible
        var report = PressAndFinish(w, vm, Key.F5);
        Assert.Single(report.Failures);
        var item = Assert.Single(vm.Jobs.Items);
        Assert.True(item.IsFinished);
        Assert.Equal("Partially succeeded", item.StateText);
        item.DismissCommand.Execute(null);
        Assert.Empty(vm.Jobs.Items);
        w.Close();
    }
}
