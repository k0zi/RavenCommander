using RavenCommander.Core.Localization;
using Avalonia;
using KD.Avalonia.Rice;
using KD.Avalonia.Rice.Controls;
using KD.Avalonia.Rice.Options;
using KD.Avalonia.Rice.Theming;

namespace RavenCommander.Desktop;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        // U04: the language before any text (also the messages of the argument parser and the about box)
        App.UseLanguage(Services.SettingsStore.DefaultDirectory());
        StartupOptions options;
        try
        {
            options = StartupOptions.Parse(args);
        }
        catch (ArgumentException ex)
        {
            Console.Error.WriteLine($"ravencommander: {ex.Message}");
            return 2;
        }
        // U05: a running window takes over the places of a plain start
        if (options.Tool == StartupTool.None && !options.NewInstance && options.PrintWorkingDirectoryFile is null
            && new Services.SingleInstance().TryForward(options.Paths))
            return 0;
        return BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .UseRice(o =>
            {
                o.AppInfo = new RiceAppInfo
                {
                    AppId = "RavenCommander",
                    Name = "RavenCommander",
                    Author = "RavenCommander",
                    Description = Loc.T("Two-panel file manager for Linux"),
                    // the title bar, the window (taskbar) icon and the about dialog all take it from here
                    IconUri = "avares://ravencommander/Assets/raven-commander.png",
                };
                // the soft accent gradient behind every window (Rice's default, set here so it stays the default)
                o.WindowMaterial = RiceWindowMaterial.Gradient;
                o.SupportedThemes = [.. BuiltInThemes.All];
                o.DefaultThemeId = "ubuntu";
            })
            .LogToTrace();
}
