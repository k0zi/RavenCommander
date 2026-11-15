using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using RavenCommander.Desktop.ViewModels;
using RavenCommander.Desktop.Views;

namespace RavenCommander.Desktop;

public partial class App : Application
{
    public override void Initialize()
    {
        UseLanguage(Services.SettingsStore.DefaultDirectory());
        AvaloniaXamlLoader.Load(this);
        AccessibleNames.Register();
    }

    /// <summary>U04: the language of the settings (or of the system) for every text, also those of the Rice controls.</summary>
    internal static void UseLanguage(string settingsDirectory)
    {
        // RAVENCOMMANDER_LANG overrides the setting (tests, screenshots)
        var language = Environment.GetEnvironmentVariable("RAVENCOMMANDER_LANG") is { Length: > 0 } forced
            ? forced
            : new Services.SettingsStore(settingsDirectory).App.Language;
        Core.Localization.Loc.Initialize(language, settingsDirectory);
        Localization.RiceTexts.Apply();
    }

    /// <summary>Starts the program again with the same arguments, then quits (after a language change).</summary>
    private static void Restart(IClassicDesktopStyleApplicationLifetime desktop, Services.SingleInstance instance)
    {
        // the new process has to be able to own the single-instance socket
        instance.Dispose();
        var start = new System.Diagnostics.ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false };
        if (!string.Equals(Path.GetFileNameWithoutExtension(Environment.ProcessPath), "dotnet", StringComparison.Ordinal))
        {
            foreach (var a in desktop.Args ?? [])
                start.ArgumentList.Add(a);
        }
        else
        {
            foreach (var a in Environment.GetCommandLineArgs())
                start.ArgumentList.Add(a);
        }
        System.Diagnostics.Process.Start(start)?.Dispose();
        desktop.Shutdown();
    }

    /// <summary>rc --view / --edit / --diff: only that window, on local files.</summary>
    internal static Avalonia.Controls.Window ToolWindow(StartupOptions options)
    {
        var providers = new Core.Providers.ProviderRegistry();
        providers.Register(new Linux.FileSystem.LocalFileSystemProvider());
        static Core.Locations.FileRef Ref(string path)
        {
            var l = Core.Locations.Location.LocalFromPath(path);
            return new Core.Locations.FileRef(l.Parent!, l.Name!.Value);
        }
        var settings = new Services.SettingsStore(Services.SettingsStore.DefaultDirectory());
        switch (options.Tool)
        {
            case StartupTool.View:
                var viewer = new ViewerViewModel(providers, Ref(options.ToolFiles[0]), filters: settings.App.ViewerFilters);
                var viewerWindow = new ViewerWindow { DataContext = viewer };
                viewerWindow.Opened += async (_, _) => await viewer.OpenAsync();
                return viewerWindow;
            case StartupTool.Edit:
                var editor = new EditorViewModel(providers, settings);
                var editorWindow = new EditorWindow { DataContext = editor };
                editorWindow.Opened += async (_, _) =>
                {
                    var file = Ref(options.ToolFiles[0]);
                    if (File.Exists(options.ToolFiles[0]))
                        await editor.OpenAsync(file);
                    else
                        editor.New(file);
                };
                return editorWindow;
            default:
                var diff = new DiffViewModel(providers);
                var diffWindow = new DiffWindow { DataContext = diff };
                diffWindow.Opened += async (_, _) => await diff.OpenAsync(Ref(options.ToolFiles[0]), Ref(options.ToolFiles[1]));
                return diffWindow;
        }
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var options = StartupOptions.Parse(desktop.Args ?? []);
            if (options.Tool != StartupTool.None)
            {
                desktop.MainWindow = ToolWindow(options);
            }
            else
            {
                var vm = MainViewModel.Create(options);
                if (options.KeyProfile is { } profile)
                    vm.UseKeyProfile(profile, remember: false);
                var window = new MainWindow { DataContext = vm };
                desktop.MainWindow = window;
                var instance = new Services.SingleInstance();
                vm.RestartRequested = () =>
                {
                    Restart(desktop, instance);
                    return Task.CompletedTask;
                };
                if (!options.NewInstance)
                    instance.Listen(paths => Avalonia.Threading.Dispatcher.UIThread.Post(async () =>
                    {
                        await vm.OpenForwardedAsync(paths);
                        window.Activate();
                    }));
                window.Opened += async (_, _) =>
                {
                    if (options.Paths.Count == 0)
                        await vm.RestoreSessionAsync();
                    if (options.Search is { } pattern)
                        vm.StartSearch(pattern);
                    if (options.SyncProfile is { } sync)
                        vm.ShowSync(sync);
                };
                desktop.Exit += (_, _) =>
                {
                    if (options.PrintWorkingDirectoryFile is { } file)
                        vm.PrintWorkingDirectory(file);
                    instance.Dispose();
                    vm.Dispose();
                };
            }
        }
        base.OnFrameworkInitializationCompleted();
    }
}
