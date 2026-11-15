using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using RavenCommander.Core.Commands;
using RavenCommander.Core.Jobs;
using RavenCommander.Core.Operations;
using RavenCommander.Core.Locations;
using RavenCommander.Core.Providers;
using RavenCommander.Core.Panels;
using RavenCommander.Desktop.Input;
using RavenCommander.Desktop.Services;
using RavenCommander.Linux;
using RavenCommander.Linux.FileSystem;

namespace RavenCommander.Desktop.ViewModels;

/// <summary>The window's state: two panels, the active side, the command registry and the key map.</summary>
public sealed partial class MainViewModel : ObservableObject, ICommandContext, IDisposable
{
    public MainViewModel(ProviderRegistry providers, Action<Action> post, StartupOptions start, ITrash? trash = null,
        SettingsStore? settings = null, JobJournal? journal = null)
    {
        Providers = providers;
        _post = post;
        Settings = settings ?? new SettingsStore(SettingsStore.DefaultDirectory());
        Journal = journal;
        _trash = trash as FreeDesktopTrash;
        ColorRules = Settings.LoadColorRules();
        Operations = new FileOperations(providers, trash);
        Jobs = new JobsViewModel(post);
        LeftSide = new PanelSideViewModel("left", l => CreatePanel("left", l), start.Left);
        RightSide = new PanelSideViewModel("right", l => CreatePanel("right", l), start.Right);
        LeftSide.IsActive = true;
        LeftSide.CurrentChanged += OnTabChanged;
        RightSide.CurrentChanged += OnTabChanged;
        RegisterResultLists();
        RegisterM3Providers();
        Commands = new CommandRegistry();
        KeyMap = KeyProfiles.Create(Settings.App.KeyProfile, Settings.LoadKeyOverrides());
        AppCommands.Register(Commands);
    }

    public static MainViewModel Create(StartupOptions start)
    {
        var providers = new ProviderRegistry();
        var local = new LocalFileSystemProvider();
        providers.Register(local);
        var vm = new MainViewModel(providers, a => Dispatcher.UIThread.Post(a), start, new FreeDesktopTrash(local),
            new SettingsStore(SettingsStore.DefaultDirectory()), new JobJournal(JobJournal.DefaultDirectory()));
        if (Tmds.DBus.Protocol.DBusAddress.Session is not null)
            vm.Secrets = new Network.SecretServiceStore();
        _ = vm.Left.NavigateAsync(start.Left);
        _ = vm.Right.NavigateAsync(start.Right);
        return vm;
    }

    private readonly Action<Action> _post;
    private readonly FreeDesktopTrash? _trash;

    public ProviderRegistry Providers { get; }
    public SettingsStore Settings { get; }
    /// <summary>Persisted running jobs (F03); null keeps no journal.</summary>
    public JobJournal? Journal { get; }
    /// <summary>P06: colors of the file names.</summary>
    public ColorRuleSet ColorRules { get; }

    private PanelViewModel CreatePanel(string side, Location location)
    {
        Location? previous = null;
        var panel = new PanelViewModel(side, Providers, _post, location)
        {
            ColorRules = ColorRules,
            OwnerNames = (uid, gid) =>
            {
                var users = _users ??= Linux.Platform.UserDirectory.Load();
                return users.UserName(uid) + ":" + users.GroupName(gid);
            },
        };
        panel.Model.CursorChanged += () => OnPanelCursorMoved(panel);
        panel.Model.ListingChanged += () =>
        {
            OnPanelCursorMoved(panel);
            if (panel.Model.IsLoading || panel.Location == previous)
                return;
            var before = previous;
            previous = panel.Location;
            ApplyViewProfile(panel);
            OnActiveLocationChanged(panel, before);
        };
        return panel;
    }
    public PanelSideViewModel LeftSide { get; }
    public PanelSideViewModel RightSide { get; }
    /// <summary>The shown tab of each side.</summary>
    public PanelViewModel Left => LeftSide.Current;
    public PanelViewModel Right => RightSide.Current;
    public PanelSideViewModel ActiveSide => LeftSide.IsActive ? LeftSide : RightSide;
    public CommandRegistry Commands { get; }
    public KeyMap KeyMap { get; private set; }
    public FileOperations Operations { get; }
    /// <summary>Background operations; two run at once, the rest wait in the queue (F03).</summary>
    public JobEngine JobEngine { get; } = new(maxParallel: 2);
    public JobsViewModel Jobs { get; }

    public PanelSideViewModel PassiveSide => LeftSide.IsActive ? RightSide : LeftSide;
    public PanelViewModel Active => LeftSide.IsActive ? Left : Right;
    public PanelViewModel Passive => LeftSide.IsActive ? Right : Left;

    /// <summary>Raised when the view should move keyboard focus to the active panel.</summary>
    public event Action? FocusActiveRequested;
    /// <summary>Raised when the view should focus the path editor of the active panel.</summary>
    public event Action? EditPathRequested;
    public event Action? CloseRequested;
    /// <summary>Errors and notices for the user (shown as toasts).</summary>
    public event Action<string>? Notice;

    public void Activate(PanelViewModel panel)
    {
        var left = LeftSide.Tabs.Contains(panel);
        if (left == LeftSide.IsActive && panel.IsActive)
            return;
        LeftSide.IsActive = left;
        RightSide.IsActive = !left;
        if (!ActiveSide.ShowsList)
            ClosePreview(ActiveSide); // a side with a preview has no cursor to work with
        OnPropertyChanged(nameof(Active));
        OnPropertyChanged(nameof(Passive));
        OnPropertyChanged(nameof(ActiveSide));
    }

    private void OnTabChanged()
    {
        OnPropertyChanged(nameof(Left));
        OnPropertyChanged(nameof(Right));
        OnPropertyChanged(nameof(Active));
        OnPropertyChanged(nameof(Passive));
        FocusActiveRequested?.Invoke();
    }

    public void SwitchPanel()
    {
        // a tree panel takes the keyboard; Tab inside it comes back (see the window)
        if (PassiveSide.Tree != null)
        {
            RequestFocusTree();
            return;
        }
        // the passive side shows a preview: Tab closes it instead of moving into it
        if (PassiveSide.Preview != null)
        {
            ClosePreview(PassiveSide);
            return;
        }
        Activate(Passive);
        FocusActiveRequested?.Invoke();
    }

    /// <summary>Runs the command bound to <paramref name="gesture"/> in <paramref name="context"/>; false when nothing is bound.</summary>
    public bool TryHandleGesture(string gesture, string context)
    {
        var (result, id) = Tracker.Feed(gesture, context);
        PendingChord = Tracker.Pending;
        if (result == KeyResolution.Pending)
            return true; // the first key of a chord, or a chord that ended without a command
        if (id is null || !Commands.TryGet(id, out var command) || !command.CanExecute(this))
            return false;
        _ = RunAsync(command);
        return true;
    }

    public Task ExecuteAsync(string commandId) => RunAsync(Commands.Get(commandId));

    private async Task RunAsync(CommandDefinition command)
    {
        try
        {
            await command.ExecuteAsync(this, CommandArgs.Empty, CancellationToken.None);
        }
        catch (Exception ex) when (ex is FileSystemException or IOException or ArgumentException or InvalidOperationException)
        {
            Notice?.Invoke(ex.Message);
        }
        finally
        {
            RaiseCommandExecuted();
        }
    }

    private void RaiseNotice(string message) => Notice?.Invoke(message);

    internal async Task OpenCurrentAsync()
    {
        var panel = Active;
        var file = await panel.Model.ActivateCurrentAsync();
        if (file?.RefIn(panel.Location) is not { } real)
            return;
        if (await TryOpenArchiveAsync(panel, real))
            return;
        if (real.Parent.Provider != ProviderId.Local)
        {
            await ViewAsync(); // a remote file: show it rather than handing a remote path to the desktop
            return;
        }
        DesktopLauncher.Open(real.Parent, real.Name);
    }

    internal void RequestEditPath()
    {
        Active.BeginEditPath();
        EditPathRequested?.Invoke();
    }

    internal void RequestClose() => CloseRequested?.Invoke();

    public void Dispose()
    {
        LeftSide.Preview?.Dispose();
        RightSide.Preview?.Dispose();
        _terminal?.Dispose();
        Archives.Dispose();
        Extfs.Dispose();
        PluginManager.Dispose();
        Sftp.Dispose();
        Ftp.Dispose();
        (Secrets as IDisposable)?.Dispose();
        LeftSide.Dispose();
        RightSide.Dispose();
    }
}
