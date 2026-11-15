using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using RavenCommander.Core;
using RavenCommander.Core.Providers;
using RavenCommander.Desktop.ViewModels;
using RavenCommander.Desktop.Views;
using RavenCommander.Linux.FileSystem;
using Location = RavenCommander.Core.Locations.Location;

namespace RavenCommander.Desktop.Tests;

public sealed class ThemeTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("rc-theme-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [AvaloniaFact, Requirement("P06")]
    public void File_names_without_a_color_rule_follow_the_theme_foreground()
    {
        File.WriteAllText(Path.Combine(_root, "plain.txt"), "x");
        File.WriteAllText(Path.Combine(_root, "packed.zip"), "x");
        Directory.CreateDirectory(Path.Combine(_root, "subdir"));
        var providers = new ProviderRegistry();
        providers.Register(new LocalFileSystemProvider());
        var start = new StartupOptions(Location.LocalFromPath(_root), Location.LocalFromPath(_root));
        var vm = new MainViewModel(providers, a => Dispatcher.UIThread.Post(a), start);
        _ = vm.Left.NavigateAsync(start.Left);
        _ = vm.Right.NavigateAsync(start.Right);
        var window = new MainWindow { DataContext = vm };
        window.Show();
        for (var i = 0; i < 2000 && (vm.Left.Model.IsLoading || vm.Left.Rows.Count < 3); i++)
        {
            Dispatcher.UIThread.RunJobs();
            Thread.Sleep(5);
        }
        try
        {
            foreach (var variant in new[] { ThemeVariant.Light, ThemeVariant.Dark })
            {
                Application.Current!.RequestedThemeVariant = variant;
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
                Assert.True(window.TryFindResource("RiceForegroundBrush", window.ActualThemeVariant, out var theme));
                var names = window.GetVisualDescendants().OfType<TextBlock>().Where(t => t.Classes.Contains("name")).ToList();

                Assert.All(names.Where(t => t.Text is "plain" or "subdir"),
                    t => Assert.Equal(((ISolidColorBrush)theme!).Color, ((ISolidColorBrush)t.Foreground!).Color));
                Assert.All(names.Where(t => t.Text == "packed"),
                    t => Assert.Equal(Color.Parse("#B05FC9"), ((ISolidColorBrush)t.Foreground!).Color));
            }
        }
        finally
        {
            Application.Current!.RequestedThemeVariant = ThemeVariant.Default;
            window.Close();
        }
    }
}
