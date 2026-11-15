using Avalonia;
using Avalonia.Headless;
using KD.Avalonia.Rice;
using KD.Avalonia.Rice.Theming;
using RavenCommander.Desktop.Tests;

[assembly: AvaloniaTestApplication(typeof(TestAppBuilder))]

namespace RavenCommander.Desktop.Tests;

public static class TestAppBuilder
{
    public static AppBuilder BuildAvaloniaApp()
    {
        // the texts of the tests are the English sources, whatever the language of the machine
        Environment.SetEnvironmentVariable("RAVENCOMMANDER_LANG", "en");
        return AppBuilder.Configure<App>()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions())
            .UseRice(o =>
            {
                o.SupportedThemes = [BuiltInThemes.Ubuntu];
                o.DefaultThemeId = "ubuntu";
            });
    }
}
